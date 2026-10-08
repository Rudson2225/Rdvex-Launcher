using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Application.Java;
using RedeNerd.Launcher.Core.Application.Manifests;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Instances;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Core.Application.Instances;

/// <summary>
/// Servico de lancamento de instancias do Minecraft.
/// Orquestra: selecao de Java -> construcao de classpath -> resolucao de main class -> inicio do processo.
/// </summary>
public sealed class LaunchService : ILaunchService
{
    private readonly IPathProvider _paths;
    private readonly IFileSystem _fileSystem;
    private readonly JavaRuntimeSelector _javaSelector;
    private readonly IProcessManager _processManager;
    private readonly ILauncherLog _log;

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

    public async Task<InstanceLaunchResult> LaunchAsync(InstanceLaunchContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();

        var instanceDirectory = _paths.GetInstanceDirectory(context.InstanceId);
        var minecraftDirectory = InstanceLayout.GetMinecraftDirectory(instanceDirectory);

        _log.Info("launch", $"Iniciando lancamento da instancia {context.InstanceId} ({context.InstanceName})");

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
                context.MemoryMb);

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

            _log.Info("launch", $"Processo Java iniciado com PID {handle.ProcessId}");

            return new InstanceLaunchResult
            {
                Success = true,
                ProcessId = handle.ProcessId,
            };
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

    private async Task<JavaRuntime> ResolveJavaAsync(InstanceLaunchContext context, CancellationToken cancellationToken)
    {
        var requirement = new JavaRequirement
        {
            MinimumMajor = context.Manifest.JavaMajorVersion ?? 17,
            MaximumMajor = context.Manifest.JavaMajorVersion,
            Architecture = ArchitectureKind.Unknown,
        };

        if (!string.IsNullOrWhiteSpace(context.JavaPath))
        {
            requirement.PreferredExecutablePath = context.JavaPath;
        }

        return await _javaSelector.SelectRequiredAsync(requirement, cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlyList<string> BuildClasspath(string instanceDirectory, string minecraftDirectory)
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
        int? memoryMb)
    {
        var args = new List<string>
        {
            "-cp",
            string.Join(Path.PathSeparator.ToString(), classpath),
            mainClass,
        };

        if (memoryMb.HasValue && memoryMb.Value > 0)
        {
            args.Insert(0, $"-Xmx{memoryMb.Value}m");
            args.Insert(1, $"-Xms{memoryMb.Value / 2}m");
        }

        args.Add("--gameDir");
        args.Add("."); // working directory is already set to instance directory

        args.Add("--version");
        args.Add(manifest.MinecraftVersion);

        args.Add("--versionType");
        args.Add($"RedeNerd {manifest.Loader} {manifest.LoaderVersion ?? "unknown"}");

        if (!string.IsNullOrWhiteSpace(additionalArguments))
        {
            var extraArgs = additionalArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            args.AddRange(extraArgs);
        }

        return args;
    }

    private static IReadOnlyDictionary<string, string> BuildEnvironment(JavaRuntime javaRuntime, string instanceDirectory)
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