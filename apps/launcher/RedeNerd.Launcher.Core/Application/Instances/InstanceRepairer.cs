using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Downloads;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Events;
using RedeNerd.Launcher.Core.Domain.Instances;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Core.Application.Instances;

/// <summary>
/// Repara uma instancia a partir da verdade do disco: verifica, baixa de novo
/// somente o que esta quebrado e troca cada arquivo com journal de rollback.
///
/// <para>
/// Reparo nao adivinha: ele so rebaixa arquivo que o manifest declara com URL e
/// hash. Arquivo quebrado sem origem remota (fornecido pelo usuario) volta em
/// <see cref="RepairResult.UnrepairablePaths"/> — a UI diz o que falta, o Core
/// nao inventa conteudo.
/// </para>
/// </summary>
public sealed class InstanceRepairer
{
    private readonly IFileSystem _fileSystem;
    private readonly IDownloadManager _downloads;
    private readonly InstanceStore _store;
    private readonly InstanceVerifier _verifier;
    private readonly ILauncherEventBus _events;
    private readonly ILauncherLog _log;
    private readonly FileBatchVerifier _batchVerifier;

    public InstanceRepairer(
        IFileSystem fileSystem,
        IDownloadManager downloads,
        IHashVerifier hashVerifier,
        InstanceStore store,
        InstanceVerifier verifier,
        ILauncherEventBus events,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(events);

        _fileSystem = fileSystem;
        _downloads = downloads;
        _store = store;
        _verifier = verifier;
        _events = events;
        _log = log ?? NullLauncherLog.Instance;
        _batchVerifier = new FileBatchVerifier(fileSystem, hashVerifier);
    }

    public async Task<RepairResult> RepairAsync(
        string instanceId,
        IProgress<RepairProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        PublishStage(OperationStage.Scanning, instanceId, 0, 0, 0, 0, progress);

        var report = await _verifier
            .VerifyAsync(instanceId, new VerificationOptions { VerifyHashes = true }, cancellationToken)
            .ConfigureAwait(false);

        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var instanceDirectory = _store.GetInstanceDirectory(instanceId);

        List<ManifestFileEntry> toRepair = [];
        List<string> unrepairable = [];

        foreach (var broken in report.Broken)
        {
            var entry = manifest.FindFile(broken.Path);
            if (entry is null || string.IsNullOrWhiteSpace(entry.Url))
            {
                unrepairable.Add(broken.Path);
                continue;
            }

            toRepair.Add(entry);
        }

        if (toRepair.Count == 0)
        {
            PublishStage(OperationStage.Completed, instanceId, 0, 0, 0, 0, progress);
            _log.Info(
                "repair",
                unrepairable.Count == 0
                    ? $"Instancia {instanceId} saudavel; nada a reparar."
                    : $"Instancia {instanceId}: {unrepairable.Count} arquivo(s) sem origem remota.");

            return new RepairResult
            {
                InstanceId = instanceId,
                RepairedFileCount = 0,
                UnrepairablePaths = unrepairable,
                FinalReport = report,
            };
        }

        var stagingDirectory = InstanceLayout.GetStagingDirectoryInsideInstance(
            instanceDirectory,
            InstanceLayout.StagingRepairDirectoryName);
        var commit = new InstanceCommit(_fileSystem, instanceDirectory, _log);

        try
        {
            PrepareStaging(stagingDirectory);

            var requests = BuildDownloadRequests(toRepair, stagingDirectory);
            PublishStage(OperationStage.Downloading, instanceId, 0, requests.Count, 0, 0, progress);

            var downloadProgress = new SynchronousProgress<DownloadProgressReport>(download =>
            {
                PublishStage(
                    OperationStage.Downloading,
                    instanceId,
                    download.FilesCompleted,
                    download.FilesTotal,
                    download.BytesCompleted,
                    download.BytesTotal,
                    progress,
                    download.CurrentFile);
            });

            var downloadResult = await _downloads.DownloadAsync(
                    new DownloadBatchRequest { Requests = requests },
                    downloadProgress,
                    cancellationToken)
                .ConfigureAwait(false);

            if (!downloadResult.AllSucceeded)
            {
                var failure = downloadResult.Failures[0];
                throw new LauncherException(
                    failure.ErrorCode ?? LauncherErrorCode.Unknown,
                    $"Reparo falhou ao baixar '{failure.Request.DisplayName ?? failure.Request.Url}': {failure.ErrorMessage}",
                    new Dictionary<string, string>
                    {
                        ["instanceId"] = instanceId,
                        ["file"] = failure.Request.DisplayName ?? string.Empty,
                    });
            }

            PublishStage(OperationStage.Verifying, instanceId, 0, requests.Count, 0, 0, progress);
            var stagedProblems = await _batchVerifier
                .VerifyAsync(stagingDirectory, toRepair, verifyHashes: true, cancellationToken)
                .ConfigureAwait(false);
            if (stagedProblems.Count > 0)
            {
                throw new LauncherException(
                    LauncherErrorCode.HashMismatch,
                    $"Staging do reparo ficou divergente: {string.Join("; ", stagedProblems)}",
                    new Dictionary<string, string> { ["instanceId"] = instanceId });
            }

            PublishStage(OperationStage.Committing, instanceId, 0, requests.Count, 0, 0, progress);
            foreach (var entry in toRepair)
            {
                cancellationToken.ThrowIfCancellationRequested();
                commit.Place(entry.Path, stagingDirectory);
            }

            // Prova pos-commit: o arquivo no caminho vivo e o que o manifest pede.
            // Se algo saiu errado no caminho entre staging e destino, desfaz tudo.
            var liveProblems = await _batchVerifier
                .VerifyAsync(instanceDirectory, toRepair, verifyHashes: true, cancellationToken)
                .ConfigureAwait(false);
            if (liveProblems.Count > 0)
            {
                throw new LauncherException(
                    LauncherErrorCode.HashMismatch,
                    $"Arquivo reparado nao bate no destino final: {string.Join("; ", liveProblems)}",
                    new Dictionary<string, string> { ["instanceId"] = instanceId });
            }

            commit.Cleanup();
            DeleteQuietly(stagingDirectory);

            var finalReport = report with { Files = RebuildAsOk(report, toRepair, instanceDirectory) };
            PublishStage(OperationStage.Completed, instanceId, requests.Count, requests.Count, 0, 0, progress);
            _events.Publish(new InstanceRepairedEvent
            {
                InstanceId = instanceId,
                RepairedFileCount = toRepair.Count,
            });

            _log.Info(
                "repair",
                $"Instancia {instanceId}: {toRepair.Count} arquivo(s) reparado(s), {unrepairable.Count} sem origem.");

            return new RepairResult
            {
                InstanceId = instanceId,
                RepairedFileCount = toRepair.Count,
                UnrepairablePaths = unrepairable,
                FinalReport = finalReport,
            };
        }
        catch (Exception exception)
        {
            commit.Rollback();
            DeleteQuietly(stagingDirectory);

            var mapped = LauncherException.From(exception, "repair");
            PublishStage(OperationStage.RolledBack, instanceId, 0, 0, 0, 0, progress);
            _events.Publish(new LauncherErrorEvent
            {
                InstanceId = instanceId,
                Code = mapped.Code,
                Message = mapped.Message,
                Retryable = mapped.Retryable,
                Operation = "repair",
            });

            _log.Warning("repair", $"Reparo de {instanceId} falhou e foi revertido: {mapped.Code}");

            throw mapped;
        }
    }

    /// <summary>
    /// Marcas reparadas viram Ok no relatorio final, com o tamanho lido do
    /// disco — elas passaram na verificacao pos-commit, entao dizer "Ok" aqui
    /// e reportar fato, nao esperanca.
    /// </summary>
    private List<InstanceFileVerification> RebuildAsOk(
        InstanceVerificationReport report,
        IReadOnlyList<ManifestFileEntry> repaired,
        string instanceDirectory)
    {
        var repairedPaths = repaired
            .Select(static entry => entry.Path)
            .ToHashSet(StringComparer.Ordinal);

        var rebuilt = report.Files
            .Select(file => repairedPaths.Contains(file.Path)
                ? new InstanceFileVerification
                {
                    Path = file.Path,
                    Verdict = FileVerificationVerdict.Ok,
                    ActualSize = ReadLength(instanceDirectory, file.Path),
                    ExpectedSize = file.ExpectedSize,
                }
                : file)
            .ToList();

        return rebuilt;
    }

    private long ReadLength(string instanceDirectory, string relativePath)
    {
        try
        {
            return _fileSystem.GetFileLength(InstanceLayout.ResolveFile(instanceDirectory, relativePath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or LauncherException)
        {
            return 0;
        }
    }

    private void PrepareStaging(string stagingDirectory)
    {
        if (_fileSystem.DirectoryExists(stagingDirectory))
        {
            _fileSystem.DeleteDirectory(stagingDirectory, recursive: true);
        }

        _fileSystem.CreateDirectory(stagingDirectory);
    }

    private static List<DownloadRequest> BuildDownloadRequests(
        List<ManifestFileEntry> entries,
        string stagingDirectory)
    {
        var requests = new List<DownloadRequest>(entries.Count);

        foreach (var entry in entries)
        {
            // Classificacao ja garantiu URL; o `!` aqui e conferido, nao suposto.
            requests.Add(new DownloadRequest
            {
                Url = entry.Url!,
                DestinationPath = InstanceLayout.ResolveFile(stagingDirectory, entry.Path),
                ExpectedSize = entry.Size,
                ExpectedHash = entry.StrongestHash,
                DisplayName = entry.Path,
            });
        }

        return requests;
    }

    private void DeleteQuietly(string directory)
    {
        try
        {
            if (_fileSystem.DirectoryExists(directory))
            {
                _fileSystem.DeleteDirectory(directory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning("repair", $"Staging nao pôde ser limpo ({directory}): {exception.Message}");
        }
    }

    private void PublishStage(
        OperationStage stage,
        string instanceId,
        int filesCompleted,
        int filesTotal,
        long bytesCompleted,
        long bytesTotal,
        IProgress<RepairProgressEvent>? progress,
        string? currentFile = null)
    {
        var notification = new RepairProgressEvent
        {
            InstanceId = instanceId,
            Stage = stage,
            FilesCompleted = filesCompleted,
            FilesTotal = filesTotal,
            BytesCompleted = bytesCompleted,
            BytesTotal = bytesTotal,
            CurrentFile = currentFile,
        };

        _events.Publish(notification);
        progress?.Report(notification);
    }
}
