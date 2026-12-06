using System.Text.Json;
using System.Text.Json.Serialization;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Desktop.Cli;

/// <summary>
/// Executa um comando sem UI: dados vao para <c>stdout</c>, logs e erros para
/// <c>stderr</c>. Nao referencia Avalonia nem encerra o processo — devolve o
/// exit code para o <c>Main</c>.
/// </summary>
internal sealed class CliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ILauncherCommands _commands;
    private readonly HttpClient _httpClient;
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;

    public CliRunner(ILauncherCommands commands, HttpClient httpClient, TextWriter stdout, TextWriter stderr)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _stdout = stdout ?? throw new ArgumentNullException(nameof(stdout));
        _stderr = stderr ?? throw new ArgumentNullException(nameof(stderr));
    }

    public async Task<int> RunAsync(CliCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        try
        {
            switch (command.Kind)
            {
                case CliCommandKind.Help:
                    CliOutput.WriteUsage(_stdout);
                    return 0;

                case CliCommandKind.Version:
                    _stdout.WriteLine(CliOutput.Version);
                    return 0;

                case CliCommandKind.CheckJava:
                    return await CheckJavaAsync(cancellationToken).ConfigureAwait(false);

                case CliCommandKind.ListInstances:
                    return await ListInstancesAsync(cancellationToken).ConfigureAwait(false);

                case CliCommandKind.Install:
                    return await InstallAsync(command.Argument!, cancellationToken).ConfigureAwait(false);

                case CliCommandKind.Launch:
                    return await LaunchAsync(command.Argument!, cancellationToken).ConfigureAwait(false);

                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(command),
                        command.Kind,
                        "O modo com interface nao passa pelo runner headless.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _stderr.WriteLine("Operacao cancelada.");
            return 1;
        }
        catch (LauncherException exception)
        {
            _stderr.WriteLine($"Erro ({exception.Code}): {exception.Message}");
            return 1;
        }
        catch (HttpRequestException exception)
        {
            _stderr.WriteLine($"Falha de rede: {exception.Message}");
            return 1;
        }
        catch (Exception exception)
        {
            _stderr.WriteLine($"Erro: {exception.Message}");
            return 1;
        }
    }

    private async Task<int> CheckJavaAsync(CancellationToken cancellationToken)
    {
        var runtimes = await _commands.ListJavaRuntimesAsync(cancellationToken).ConfigureAwait(false);
        if (runtimes.Count == 0)
        {
            _stderr.WriteLine("Nenhum Java encontrado nesta maquina.");
            return 1;
        }

        foreach (var runtime in runtimes)
        {
            _stdout.WriteLine(
                $"major={runtime.MajorVersion} vendor={runtime.Vendor ?? "desconhecido"} path={runtime.ExecutablePath}");
        }

        return 0;
    }

    private async Task<int> ListInstancesAsync(CancellationToken cancellationToken)
    {
        var manifests = await _commands.ListInstancesAsync(cancellationToken).ConfigureAwait(false);
        var statuses = await _commands.GetRuntimeStatusesAsync(cancellationToken).ConfigureAwait(false);
        var statusById = statuses.ToDictionary(static status => status.InstanceId, StringComparer.Ordinal);

        var items = new List<CliInstance>(manifests.Count);
        foreach (var manifest in manifests)
        {
            statusById.TryGetValue(manifest.InstanceId, out var status);
            items.Add(new CliInstance
            {
                Id = manifest.InstanceId,
                Name = manifest.InstanceName,
                MinecraftVersion = manifest.MinecraftVersion,
                Loader = manifest.Loader,
                Running = status?.IsRunning ?? false,
                ProcessId = status?.ProcessId,
            });
        }

        _stdout.WriteLine(JsonSerializer.Serialize(items, JsonOptions));
        return 0;
    }

    private async Task<int> InstallAsync(string source, CancellationToken cancellationToken)
    {
        var manifest = await LoadManifestAsync(source, cancellationToken).ConfigureAwait(false);
        var progress = new StderrInstallProgress(_stderr);
        var installed = await _commands
            .InstallAsync(new InstallRequest { Manifest = manifest }, progress, cancellationToken)
            .ConfigureAwait(false);

        _stdout.WriteLine(installed.InstanceId);
        return 0;
    }

    private async Task<LauncherManifest> LoadManifestAsync(string source, CancellationToken cancellationToken)
    {
        var manifests = new ManifestService();

        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var json = await _httpClient.GetStringAsync(uri, cancellationToken).ConfigureAwait(false);
            var remote = manifests.Parse(json);
            manifests.EnsureValid(remote);
            return remote;
        }

        if (source.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
        {
            return MrpackImportService.Import(source, manifests);
        }

        var localJson = await File.ReadAllTextAsync(source, cancellationToken).ConfigureAwait(false);
        var local = manifests.Parse(localJson);
        manifests.EnsureValid(local);
        return local;
    }

    private async Task<int> LaunchAsync(string instanceId, CancellationToken cancellationToken)
    {
        var manifest = await _commands.FindInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            _stderr.WriteLine($"Instancia '{instanceId}' nao encontrada.");
            return 1;
        }

        var context = new InstanceLaunchContext
        {
            InstanceId = manifest.InstanceId,
            InstanceName = manifest.InstanceName,
            Manifest = manifest,
        };

        var result = await _commands.LaunchAsync(context, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            var reason = result.ErrorMessage ?? result.ErrorCode?.ToString() ?? "erro desconhecido";
            _stderr.WriteLine($"Falha ao iniciar '{instanceId}': {reason}");
            return 1;
        }

        _stdout.WriteLine($"instanceId={manifest.InstanceId} pid={result.ProcessId}");
        return 0;
    }

    private sealed class CliInstance
    {
        public required string Id { get; init; }

        public required string Name { get; init; }

        public required string MinecraftVersion { get; init; }

        public required string Loader { get; init; }

        public required bool Running { get; init; }

        public int? ProcessId { get; init; }
    }

    /// <summary>Progresso no stderr: uma linha por etapa e a cada 10% de arquivos.</summary>
    private sealed class StderrInstallProgress : IProgress<InstallProgressEvent>
    {
        private readonly TextWriter _writer;
        private OperationStage? _lastStage;
        private int _lastPercent = -1;

        public StderrInstallProgress(TextWriter writer)
        {
            _writer = writer;
        }

        public void Report(InstallProgressEvent value)
        {
            ArgumentNullException.ThrowIfNull(value);

            var percent = value.FilesTotal > 0
                ? (int)((long)value.FilesCompleted * 100 / value.FilesTotal)
                : 0;

            var newStage = value.Stage != _lastStage;
            if (!newStage && percent < _lastPercent + 10)
            {
                return;
            }

            _lastStage = value.Stage;
            _lastPercent = percent;

            _writer.WriteLine(value.FilesTotal > 0
                ? $"[{value.Stage}] {value.FilesCompleted}/{value.FilesTotal} ({percent}%)"
                : $"[{value.Stage}]");
        }
    }
}
