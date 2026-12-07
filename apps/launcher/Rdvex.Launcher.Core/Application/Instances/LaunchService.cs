using System.Collections.Concurrent;
using System.Text.Json;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Application.Java;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Servico de lancamento de instancias do Minecraft.
/// Orquestra: selecao de Java -> construcao de classpath -> resolucao de main class -> inicio do processo.
///
/// <para>
/// <b>Posse do processo:</b> o <see cref="IProcessHandle"/> fica neste servico,
/// nao no resultado do lancamento. <see cref="Dispose"/> solta os handles sem
/// encerrar as JVMs: fechar o launcher nao e parar o jogo. Para encerrar de
/// verdade existe <see cref="IProcessHandle.KillAsync"/>, que e uma acao
/// explicita de quem pediu.
/// </para>
/// <para>
/// <b>Sobrevivencia:</b> cada lancamento grava <c>instance.lock</c> com o PID do
/// filho. Na proxima abertura,
/// <see cref="ReconcileOrphanedInstancesAsync"/> le esses locks e readota as
/// JVMs vivas sem reinicia-las; locks de PIDs mortos ou ilegiveis sao removidos.
/// </para>
/// </summary>
public sealed class LaunchService : ILaunchService, IInstanceRuntimeProbe, IDisposable
{
    /// <summary>
    /// Folga entre o inicio real do processo e a gravacao do lock. Relogio e
    /// agendamento nao sao instantaneos; 2 minutos cobrem a escrita local sem
    /// esconder uma reciclagem de PID que, na pratica, leva bem mais que isso.
    /// </summary>
    private static readonly TimeSpan LockClockTolerance = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Espera maxima pelo fim do processo depois do kill. O kill ja foi aceito;
    /// o prazo existe para a UI nao pendurar num adapter que nao sinaliza a saida.
    /// </summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    private readonly IPathProvider _paths;
    private readonly IFileSystem _fileSystem;
    private readonly JavaRuntimeSelector _javaSelector;
    private readonly IProcessManager _processManager;
    private readonly ILauncherLog _log;
    private readonly ConcurrentDictionary<string, RunningInstance> _running = new(StringComparer.Ordinal);
    private bool _disposed;

    public LaunchService(
        IPathProvider paths,
        IFileSystem fileSystem,
        JavaRuntimeSelector javaSelector,
        IProcessManager processManager,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(javaSelector);
        ArgumentNullException.ThrowIfNull(processManager);

        _paths = paths;
        _fileSystem = fileSystem;
        _javaSelector = javaSelector;
        _processManager = processManager;
        _log = log ?? NullLauncherLog.Instance;
    }

    /// <summary>Instancias com processo vivo conhecido nesta sessao (lancadas ou readotadas).</summary>
    public IReadOnlyList<RunningInstance> RunningInstances =>
        _running.Values.OrderBy(static instance => instance.InstanceId, StringComparer.Ordinal).ToList();

    public async Task<InstanceLaunchResult> LaunchAsync(InstanceLaunchContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Validate();
        ObjectDisposedException.ThrowIf(_disposed, this);

        var instanceDirectory = _paths.GetInstanceDirectory(context.InstanceId);
        var minecraftDirectory = InstanceLayout.GetMinecraftDirectory(instanceDirectory);

        _log.Info("launch", $"Iniciando lancamento da instancia {context.InstanceId} ({context.InstanceName})");

        try
        {
            var alreadyRunning = await TryGetRunningAsync(context.InstanceId, instanceDirectory, cancellationToken).ConfigureAwait(false);
            if (alreadyRunning is not null)
            {
                _log.Info(
                    "launch",
                    $"Instancia '{context.InstanceId}' ja esta rodando (PID {alreadyRunning.ProcessId}); nenhum processo novo foi iniciado.");
                return new InstanceLaunchResult
                {
                    Success = true,
                    ProcessId = alreadyRunning.ProcessId,
                };
            }

            // Reserva exclusiva antes do Process.Start: dois lancamentos na mesma
            // instancia (mesmo em processos diferentes do launcher) nao podem
            // iniciar duas JVMs. A reserva e sempre liberada no finally.
            if (!InstanceLockFile.TryAcquireLaunchReservation(
                    instanceDirectory,
                    Environment.ProcessId,
                    DateTimeOffset.UtcNow))
            {
                var concurrent = await TryGetRunningAsync(context.InstanceId, instanceDirectory, cancellationToken)
                    .ConfigureAwait(false);
                if (concurrent is not null)
                {
                    _log.Info(
                        "launch",
                        $"Instancia '{context.InstanceId}' iniciada por um lancamento concorrente (PID {concurrent.ProcessId}).");
                    return new InstanceLaunchResult
                    {
                        Success = true,
                        ProcessId = concurrent.ProcessId,
                    };
                }

                _log.Warning(
                    "launch",
                    $"Instancia '{context.InstanceId}' ja esta sendo iniciada por outro lancamento; nenhum processo novo foi iniciado.");
                return new InstanceLaunchResult
                {
                    Success = false,
                    ErrorMessage = "A instancia ja esta sendo iniciada por outro lancamento.",
                    ErrorCode = LauncherErrorCode.InvalidState,
                };
            }

            try
            {
                var javaRuntime = await ResolveJavaAsync(context, cancellationToken).ConfigureAwait(false);
                var classpath = BuildClasspath(instanceDirectory, minecraftDirectory);
                var mainClass = await ResolveMainClassAsync(instanceDirectory, context.Manifest).ConfigureAwait(false);

                var arguments = BuildJavaArguments(
                    classpath,
                    mainClass,
                    context.Manifest,
                    context.AdditionalArguments,
                    context.MemoryMb,
                    context.MinimumMemoryMb,
                    context.MaximumMemoryMb);

                var environment = BuildEnvironment(javaRuntime, instanceDirectory);

                var request = new ProcessStartRequest
                {
                    ExecutablePath = javaRuntime.ExecutablePath,
                    Arguments = arguments,
                    WorkingDirectory = instanceDirectory,
                    EnvironmentVariables = environment,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };

                _log.Debug("launch", $"Comando: {javaRuntime.ExecutablePath} {string.Join(" ", arguments)}");

                var handle = await _processManager.StartAsync(request, cancellationToken).ConfigureAwait(false);
                var processId = checked((int)handle.ProcessId);

                var snapshot = new InstanceLock
                {
                    Pid = processId,
                    InstanceId = context.InstanceId,
                    StartedAtUtc = DateTimeOffset.UtcNow,
                    ExecutablePath = javaRuntime.ExecutablePath,
                };

                // O processo ja existe: a partir daqui o lancamento nao pode "desistir"
                // por causa do lock. Uma falha de escrita vira log; o jogo continua.
                await WriteLockAsync(instanceDirectory, snapshot).ConfigureAwait(false);

                _running[context.InstanceId] = new RunningInstance
                {
                    InstanceId = context.InstanceId,
                    ProcessId = processId,
                    StartedAtUtc = snapshot.StartedAtUtc,
                    InstanceDirectory = instanceDirectory,
                    Handle = handle,
                };

                ObserveExit(handle, instanceDirectory, processId);

                _log.Info("launch", $"Processo Java iniciado com PID {processId}");

                return new InstanceLaunchResult
                {
                    Success = true,
                    ProcessId = processId,
                };
            }
            finally
            {
                InstanceLockFile.DeleteLaunchReservation(_fileSystem, instanceDirectory);
            }
        }
        catch (LauncherException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _log.Error("launch", $"Falha ao iniciar instancia {context.InstanceId}: {exception.Message}", exception);
            return new InstanceLaunchResult
            {
                Success = false,
                ErrorMessage = exception.Message,
                ErrorCode = LauncherErrorCode.ProcessError,
            };
        }
    }

    /// <summary>
    /// Estado de execucao da instancia. Consulta o dicionario desta sessao e, se
    /// nao houver handle vivo, o <c>instance.lock</c> via reconciliacao — que ja
    /// readota PID vivo e remove lock de PID morto/corrompido. Instancia valida
    /// sem lock e simplesmente parada.
    /// </summary>
    public async Task<InstanceRuntimeStatus> GetStatusAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var instanceDirectory = _paths.GetInstanceDirectory(instanceId);
        var running = await TryGetRunningAsync(instanceId, instanceDirectory, cancellationToken).ConfigureAwait(false);

        return running is null
            ? new InstanceRuntimeStatus
            {
                InstanceId = instanceId,
                IsRunning = false,
            }
            : new InstanceRuntimeStatus
            {
                InstanceId = instanceId,
                IsRunning = true,
                ProcessId = running.ProcessId,
                StartedAtUtc = running.StartedAtUtc,
            };
    }

    /// <summary>
    /// Encerra a JVM da instancia. Diferente de <see cref="Dispose"/>: aqui o
    /// kill e o pedido explicito, nao um efeito de shutdown. Falso quando nao ha
    /// processo vivo — parar uma instancia ja parada nao e erro.
    /// </summary>
    public async Task<bool> StopAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var instanceDirectory = _paths.GetInstanceDirectory(instanceId);
        var running = await TryGetRunningAsync(instanceId, instanceDirectory, cancellationToken).ConfigureAwait(false);
        if (running is null)
        {
            return false;
        }

        await running.Handle.KillAsync(cancellationToken).ConfigureAwait(false);

        // O observer de saida pode descartar o handle no meio da espera: processo
        // descartado pelo observer ja saiu, mesmo desfecho do WaitForExit.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StopTimeout);
        try
        {
            await running.Handle.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Prazo esgotado: HasExited abaixo decide se o kill valeu.
        }
        catch (ObjectDisposedException)
        {
        }

        if (!HasExitedSafe(running.Handle))
        {
            _log.Warning(
                "launch",
                $"Kill do PID {running.ProcessId} da instancia '{instanceId}' nao confirmou saida em " +
                $"{StopTimeout.TotalSeconds:0}s; estado preservado para a reconciliacao.");
            return false;
        }

        // TryRemove: o observer pode ter removido o registro antes; isso nao e
        // corrida perdida, e o mesmo desfecho.
        _running.TryRemove(instanceId, out _);
        running.Handle.Dispose();

        // RemoveLockIfOwned, nao Delete cego: um lancamento novo pode ter
        // sobrescrito o lock entre o kill e esta limpeza.
        await RemoveLockIfOwnedAsync(instanceDirectory, running.ProcessId).ConfigureAwait(false);

        _log.Info("launch", $"Instancia '{instanceId}' parada (PID {running.ProcessId}).");
        return true;
    }

    public async Task<IReadOnlyList<InstanceReconciliation>> ReconcileOrphanedInstancesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var reports = new List<InstanceReconciliation>();
        if (!_fileSystem.DirectoryExists(_paths.InstancesDirectory))
        {
            return reports;
        }

        var directories = _fileSystem
            .EnumerateDirectories(_paths.InstancesDirectory)
            .Select(directory => Path.IsPathRooted(directory)
                ? directory
                : Path.Combine(_paths.InstancesDirectory, directory))
            .Where(static directory => !Path.GetFileName(directory).StartsWith('.'))
            .OrderBy(static directory => directory, StringComparer.Ordinal);

        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var instanceId = Path.GetFileName(directory);
            if (!InstanceIdRule.IsValid(instanceId) ||
                !_fileSystem.FileExists(InstanceLayout.GetLockPath(directory)))
            {
                continue;
            }

            reports.Add(await ReconcileInstanceAsync(instanceId, directory, cancellationToken).ConfigureAwait(false));
        }

        return reports;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Detach, never kill: soltar o handle libera o Process do lado do launcher,
        // mas o adapter mantem os pipes e o processo-filho vivos. O jogo continua.
        foreach (var running in _running.Values)
        {
            running.Handle.Dispose();
        }

        _running.Clear();
    }

    private async Task<RunningInstance?> TryGetRunningAsync(
        string instanceId,
        string instanceDirectory,
        CancellationToken cancellationToken)
    {
        if (_running.TryGetValue(instanceId, out var current))
        {
            if (!current.Handle.HasExited)
            {
                return current;
            }

            _running.TryRemove(instanceId, out _);
            current.Handle.Dispose();
        }

        if (!_fileSystem.FileExists(InstanceLayout.GetLockPath(instanceDirectory)))
        {
            return null;
        }

        var reconciliation = await ReconcileInstanceAsync(instanceId, instanceDirectory, cancellationToken).ConfigureAwait(false);
        return reconciliation.State == InstanceReconciliationState.Running &&
               _running.TryGetValue(instanceId, out var adopted)
            ? adopted
            : null;
    }

    private async Task<InstanceReconciliation> ReconcileInstanceAsync(
        string instanceId,
        string instanceDirectory,
        CancellationToken cancellationToken)
    {
        if (_running.TryGetValue(instanceId, out var current) && !current.Handle.HasExited)
        {
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Running,
                ProcessId = current.ProcessId,
            };
        }

        InstanceLock? snapshot;
        try
        {
            snapshot = await InstanceLockFile
                .ReadAsync(_fileSystem, instanceDirectory, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.Warning("launch", $"instance.lock ilegivel em '{instanceId}': {exception.Message}. Removendo o lock.");
            InstanceLockFile.Delete(_fileSystem, instanceDirectory);
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Corrupt,
                Detail = exception.Message,
            };
        }

        if (snapshot is null)
        {
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Removed,
                Detail = "instance.lock ausente.",
            };
        }

        if (!string.Equals(snapshot.InstanceId, instanceId, StringComparison.Ordinal))
        {
            const string Detail = "instance.lock aponta para outra instancia.";
            _log.Warning("launch", $"instance.lock de '{instanceId}' aponta para '{snapshot.InstanceId}'. {Detail} Removendo.");
            InstanceLockFile.Delete(_fileSystem, instanceDirectory);
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Corrupt,
                ProcessId = snapshot.Pid,
                Detail = Detail,
            };
        }

        IProcessHandle? handle;
        try
        {
            handle = await _processManager.TryAttachAsync(snapshot.Pid, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Warning(
                "launch",
                $"Falha ao inspecionar o PID {snapshot.Pid} da instancia '{instanceId}': {exception.Message}. Lock preservado.");
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Unknown,
                ProcessId = snapshot.Pid,
                Detail = exception.Message,
            };
        }

        if (handle is null)
        {
            _log.Info(
                "launch",
                $"Instancia '{instanceId}' com lock do PID {snapshot.Pid} nao esta mais rodando. Removendo o lock.");
            InstanceLockFile.Delete(_fileSystem, instanceDirectory);
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Removed,
                ProcessId = snapshot.Pid,
            };
        }

        if (IsLikelyRecycled(snapshot, handle))
        {
            _log.Warning(
                "launch",
                $"PID {snapshot.Pid} da instancia '{instanceId}' parece reciclado: processo iniciou em " +
                $"{handle.StartTimeUtc:O}, lock gravado em {snapshot.StartedAtUtc:O}. Removendo sem readotar.");
            handle.Dispose();
            InstanceLockFile.Delete(_fileSystem, instanceDirectory);
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Recycled,
                ProcessId = snapshot.Pid,
            };
        }

        if (!HasCompatibleProcessName(snapshot, handle))
        {
            _log.Warning(
                "launch",
                $"PID {snapshot.Pid} da instancia '{instanceId}' tem nome '{handle.ProcessName}', esperado " +
                $"'{Path.GetFileNameWithoutExtension(snapshot.ExecutablePath)}'. Processo alheio; lock removido sem readotar.");
            handle.Dispose();
            InstanceLockFile.Delete(_fileSystem, instanceDirectory);
            return new InstanceReconciliation
            {
                InstanceId = instanceId,
                State = InstanceReconciliationState.Recycled,
                ProcessId = snapshot.Pid,
                Detail = "Nome do processo diverge do executavel gravado no lock.",
            };
        }

        _running[instanceId] = new RunningInstance
        {
            InstanceId = instanceId,
            ProcessId = snapshot.Pid,
            StartedAtUtc = snapshot.StartedAtUtc,
            InstanceDirectory = instanceDirectory,
            Handle = handle,
        };

        ObserveExit(handle, instanceDirectory, snapshot.Pid);

        _log.Info("launch", $"Instancia '{instanceId}' readotada: PID {snapshot.Pid} ja estava rodando, JVM nao reiniciada.");
        return new InstanceReconciliation
        {
            InstanceId = instanceId,
            State = InstanceReconciliationState.Running,
            ProcessId = snapshot.Pid,
        };
    }

    private static bool IsLikelyRecycled(InstanceLock snapshot, IProcessHandle handle) =>
        handle.StartTimeUtc is { } startTimeUtc &&
        startTimeUtc > snapshot.StartedAtUtc + LockClockTolerance;

    /// <summary>Handle descartado conta como processo encerrado (o adapter so descarta depois da saida).</summary>
    private static bool HasExitedSafe(IProcessHandle handle)
    {
        try
        {
            return handle.HasExited;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>
    /// So readota quando o nome do processo bate com o executavel do lock. Sem
    /// nome (adapter nao informa) nao ha como provar que e outro processo; o
    /// horario de inicio continua sendo o sinal disponivel.
    /// </summary>
    private static bool HasCompatibleProcessName(InstanceLock snapshot, IProcessHandle handle)
    {
        var expectedName = Path.GetFileNameWithoutExtension(snapshot.ExecutablePath);
        if (handle.ProcessName is not { Length: > 0 } actualName || expectedName.Length == 0)
        {
            return true;
        }

        return string.Equals(actualName, expectedName, StringComparison.OrdinalIgnoreCase);
    }

    private async Task WriteLockAsync(string instanceDirectory, InstanceLock snapshot)
    {
        try
        {
            await InstanceLockFile
                .WriteAsync(_fileSystem, instanceDirectory, snapshot, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // O jogo ja esta rodando: devolver falha agora seria mentira. Sem lock o
            // processo vira orfao nao readotavel; o log e a unica evidencia.
            _log.Error(
                "launch",
                $"Falha ao gravar instance.lock em '{instanceDirectory}': {exception.Message}",
                exception);
        }
    }

    private void ObserveExit(IProcessHandle handle, string instanceDirectory, int processId) =>
        _ = ObserveExitAsync(handle, instanceDirectory, processId);

    private async Task ObserveExitAsync(IProcessHandle handle, string instanceDirectory, int processId)
    {
        try
        {
            await handle.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await RemoveLockIfOwnedAsync(instanceDirectory, processId).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Debug("launch", $"Falha ao observar o fim do PID {processId}: {exception.Message}");
        }
        finally
        {
            handle.Dispose();
        }
    }

    private async Task RemoveLockIfOwnedAsync(string instanceDirectory, int processId)
    {
        try
        {
            var current = await InstanceLockFile
                .ReadAsync(_fileSystem, instanceDirectory, CancellationToken.None)
                .ConfigureAwait(false);

            // Outro lancamento pode ter sobrescrito o lock com um PID novo entre a
            // saida e esta limpeza; apagar cegamente deixaria a nova JVM sem lock.
            if (current?.Pid == processId)
            {
                InstanceLockFile.Delete(_fileSystem, instanceDirectory);
            }
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _log.Debug(
                "launch",
                $"instance.lock de '{instanceDirectory}' nao pode ser limpo apos a saida do PID {processId}: {exception.Message}");
        }
    }

    private async Task<JavaRuntime> ResolveJavaAsync(InstanceLaunchContext context, CancellationToken cancellationToken)
    {
        var requirement = new JavaRequirement
        {
            MinimumMajor = context.Manifest.JavaMajorVersion ?? 17,
            MaximumMajor = context.Manifest.JavaMajorVersion,
            Architecture = ArchitectureKind.Unknown,
            PreferredExecutablePath = string.IsNullOrWhiteSpace(context.JavaPath) ? null : context.JavaPath,
        };

        return await _javaSelector.SelectRequiredAsync(requirement, cancellationToken).ConfigureAwait(false);
    }

    private List<string> BuildClasspath(string instanceDirectory, string minecraftDirectory)
    {
        var entries = new List<string>();

        var librariesDirectory = Path.Combine(minecraftDirectory, "libraries");
        if (_fileSystem.DirectoryExists(librariesDirectory))
        {
            var jarFiles = _fileSystem.EnumerateFiles(librariesDirectory, "*.jar", true);
            entries.AddRange(jarFiles.OrderBy(static f => f, StringComparer.Ordinal));
        }

        var versionsDirectory = Path.Combine(minecraftDirectory, "versions");
        if (_fileSystem.DirectoryExists(versionsDirectory))
        {
            var versionJarFiles = _fileSystem.EnumerateFiles(versionsDirectory, "*.jar", true);
            entries.AddRange(versionJarFiles.OrderBy(static f => f, StringComparer.Ordinal));
        }

        var nativeDirectories = new[]
        {
            Path.Combine(librariesDirectory, "natives"),
            Path.Combine(minecraftDirectory, "natives"),
        };

        foreach (var nativeDir in nativeDirectories)
        {
            if (_fileSystem.DirectoryExists(nativeDir))
            {
                var nativeFiles = _fileSystem.EnumerateFiles(nativeDir, "*.*", true)
                    .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".so", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase));
                entries.AddRange(nativeFiles.OrderBy(static f => f, StringComparer.Ordinal));
            }
        }

        return entries;
    }

    private async Task<string> ResolveMainClassAsync(string instanceDirectory, LauncherManifest manifest)
    {
        var launcherJsonPath = Path.Combine(instanceDirectory, "launcher.json");
        if (_fileSystem.FileExists(launcherJsonPath))
        {
            try
            {
                var json = await _fileSystem.ReadAllTextAsync(launcherJsonPath, CancellationToken.None).ConfigureAwait(false);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("mainClass", out var mainClassElement))
                {
                    var mainClass = mainClassElement.GetString();
                    if (!string.IsNullOrWhiteSpace(mainClass))
                    {
                        return mainClass;
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Warning("launch", $"Falha ao ler launcher.json: {ex.Message}");
            }
        }

        return manifest.Loader switch
        {
            "forge" or "neoforge" => "net.minecraft.launchwrapper.Bootstrap",
            "fabric" => "net.minecraft.client.main.MainClass",
            "quilt" => "net.minecraft.client.main.MainClass",
            _ => "net.minecraft.client.main.MainClass",
        };
    }

    private static List<string> BuildJavaArguments(
        IReadOnlyList<string> classpath,
        string mainClass,
        LauncherManifest manifest,
        string? additionalArguments,
        int? memoryMb,
        int? minimumMemoryMb,
        int? maximumMemoryMb)
    {
        var args = new List<string>();
        var extraArgs = string.IsNullOrWhiteSpace(additionalArguments)
            ? Array.Empty<string>()
            : additionalArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (jvmOptions, programArguments) = SplitAdditionalArguments(extraArgs);

        AppendMemoryArguments(args, memoryMb, minimumMemoryMb, maximumMemoryMb, jvmOptions);
        args.AddRange(jvmOptions);

        args.Add("-cp");
        args.Add(string.Join(Path.PathSeparator.ToString(), classpath));
        args.Add(mainClass);

        args.Add("--gameDir");
        args.Add("."); // working directory is already set to instance directory

        args.Add("--version");
        args.Add(manifest.MinecraftVersion);

        args.Add("--versionType");
        args.Add($"Rdvex {manifest.Loader} {manifest.LoaderVersion ?? "unknown"}");

        args.AddRange(programArguments);

        return args;
    }

    /// <summary>
    /// -X/-D sao opcoes da JVM e so sao lidas antes da main class; o resto e
    /// argumento do jogo e pertence ao depois dela.
    /// </summary>
    private static (List<string> JvmOptions, List<string> ProgramArguments) SplitAdditionalArguments(
        IReadOnlyList<string> extraArgs)
    {
        var jvmOptions = new List<string>();
        var programArguments = new List<string>();

        foreach (var argument in extraArgs)
        {
            if (argument.StartsWith("-X", StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith("-D", StringComparison.OrdinalIgnoreCase))
            {
                jvmOptions.Add(argument);
            }
            else
            {
                programArguments.Add(argument);
            }
        }

        return (jvmOptions, programArguments);
    }

    /// <summary>
    /// -Xms/-Xmx antes da main class, de onde a JVM os le. Precedencia:
    /// Minimum/MaximumMemoryMb &gt; MemoryMb legado. Se o usuario ja passou o
    /// mesmo flag em <paramref name="extraArgs"/>, o valor dele vence — so o
    /// flag ausente e preenchido.
    /// </summary>
    private static void AppendMemoryArguments(
        List<string> args,
        int? memoryMb,
        int? minimumMemoryMb,
        int? maximumMemoryMb,
        IReadOnlyList<string> extraArgs)
    {
        var legacy = memoryMb is > 0 ? memoryMb : null;
        var minimum = minimumMemoryMb is > 0 ? minimumMemoryMb : legacy / 2;
        var maximum = maximumMemoryMb is > 0 ? maximumMemoryMb : legacy;

        if (minimum is { } minValue && !HasJvmOption(extraArgs, "-Xms"))
        {
            args.Add($"-Xms{minValue}M");
        }

        if (maximum is { } maxValue && !HasJvmOption(extraArgs, "-Xmx"))
        {
            args.Add($"-Xmx{maxValue}M");
        }
    }

    private static bool HasJvmOption(IReadOnlyList<string> args, string prefix) =>
        args.Any(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, string> BuildEnvironment(JavaRuntime javaRuntime, string instanceDirectory)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var javaHome = Path.GetDirectoryName(Path.GetDirectoryName(javaRuntime.ExecutablePath));
        if (!string.IsNullOrEmpty(javaHome))
        {
            env["JAVA_HOME"] = javaHome;
            var pathEntries = new List<string> { Path.Combine(javaHome, "bin") };
            if (Environment.GetEnvironmentVariable("PATH") is { } existingPath)
            {
                pathEntries.Add(existingPath);
            }
            env["PATH"] = string.Join(Path.PathSeparator.ToString(), pathEntries);
        }

        var tempDir = Path.Combine(instanceDirectory, ".rn", "temp");
        env["TMP"] = tempDir;
        env["TEMP"] = tempDir;
        env["TEMPDIR"] = tempDir;

        return env;
    }
}
