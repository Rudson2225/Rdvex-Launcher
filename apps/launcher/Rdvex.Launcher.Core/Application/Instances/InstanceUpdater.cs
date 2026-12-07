using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Atualiza uma instancia instalada para um novo manifest, baixando somente o
/// que o <see cref="ManifestDiff"/> acusou.
///
/// <para>
/// O disco vivo so muda depois que tudo novo esta em staging e verificado.
/// Cada troca e um par de renames com journal em memoria
/// (<see cref="InstanceCommit"/>): erro ou cancelamento no meio desfaz na
/// ordem inversa e a instancia fica como estava — inclusive com o manifest
/// antigo, porque ele e gravado por ultimo.
/// </para>
///
/// <para>
/// Arquivo protegido (<c>saves/</c>, logs, <c>.rn/</c>) nao entra no diff como
/// alvo de escrita: se um manifest novo declarar um caminho desse tipo, a
/// operacao falha antes de qualquer movimento, nao "pula" o arquivo.
/// </para>
/// </summary>
public sealed class InstanceUpdater
{
    private readonly IFileSystem _fileSystem;
    private readonly IDownloadManager _downloads;
    private readonly IHashVerifier _hashVerifier;
    private readonly InstanceStore _store;
    private readonly ManifestService _manifests;
    private readonly ILauncherEventBus _events;
    private readonly ILauncherLog _log;
    private readonly FileBatchVerifier _stagingVerifier;

    public InstanceUpdater(
        IFileSystem fileSystem,
        IDownloadManager downloads,
        IHashVerifier hashVerifier,
        InstanceStore store,
        ManifestService manifests,
        ILauncherEventBus events,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(events);

        _fileSystem = fileSystem;
        _downloads = downloads;
        _hashVerifier = hashVerifier;
        _store = store;
        _manifests = manifests;
        _events = events;
        _log = log ?? NullLauncherLog.Instance;
        _stagingVerifier = new FileBatchVerifier(fileSystem, hashVerifier);
    }

    public async Task<LauncherManifest> UpdateAsync(
        string instanceId,
        LauncherManifest newManifest,
        IProgress<UpdateProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        _manifests.EnsureValid(newManifest);

        if (!string.Equals(instanceId, newManifest.InstanceId, StringComparison.Ordinal))
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                $"Manifest e da instancia '{newManifest.InstanceId}', nao de '{instanceId}'.",
                new Dictionary<string, string> { ["instanceId"] = instanceId });
        }

        var current = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (current.IsPinned)
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                $"Instancia '{instanceId}' esta fixada; desparine antes de atualizar.",
                new Dictionary<string, string> { ["instanceId"] = instanceId });
        }

        var diff = ManifestDiff.Compute(current, newManifest);
        var instanceDirectory = _store.GetInstanceDirectory(instanceId);
        var stagingDirectory = InstanceLayout.GetStagingDirectoryInsideInstance(
            instanceDirectory,
            InstanceLayout.StagingUpdateDirectoryName);

        PublishStage(OperationStage.Diffing, instanceId, 0, 0, 0, 0, progress);

        foreach (var entry in diff.Added.Concat(diff.Changed).Concat(diff.Removed))
        {
            if (ProtectedPaths.IsProtected(entry.Path))
            {
                throw new LauncherException(
                    LauncherErrorCode.ManifestInvalid,
                    $"Manifest novo declara caminho protegido '{entry.Path}'; atualizacao recusada.",
                    new Dictionary<string, string>
                    {
                        ["instanceId"] = instanceId,
                        ["file"] = entry.Path,
                    });
            }
        }

        List<ManifestFileEntry> transfer = [.. diff.Added, .. diff.Changed];
        var commit = new InstanceCommit(_fileSystem, instanceDirectory, _log);

        try
        {
            PrepareStaging(stagingDirectory);

            var requests = BuildDownloadRequests(transfer, stagingDirectory);
            PublishStage(OperationStage.Downloading, instanceId, 0, requests.Count, 0, 0, progress);

            if (requests.Count > 0)
            {
                var downloadProgress = new SynchronousProgress<DownloadProgressReport>(report =>
                {
                    PublishStage(
                        OperationStage.Downloading,
                        instanceId,
                        report.FilesCompleted,
                        report.FilesTotal,
                        report.BytesCompleted,
                        report.BytesTotal,
                        progress,
                        report.CurrentFile);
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
                        $"Atualizacao falhou ao baixar '{failure.Request.DisplayName ?? failure.Request.Url}': {failure.ErrorMessage}",
                        new Dictionary<string, string>
                        {
                            ["instanceId"] = instanceId,
                            ["file"] = failure.Request.DisplayName ?? string.Empty,
                        });
                }
            }

            PublishStage(OperationStage.Verifying, instanceId, requests.Count, requests.Count, 0, 0, progress);
            var problems = await _stagingVerifier
                .VerifyAsync(stagingDirectory, transfer, verifyHashes: true, cancellationToken)
                .ConfigureAwait(false);
            if (problems.Count > 0)
            {
                throw new LauncherException(
                    LauncherErrorCode.HashMismatch,
                    $"Staging da atualizacao ficou divergente: {string.Join("; ", problems)}",
                    new Dictionary<string, string>
                    {
                        ["instanceId"] = instanceId,
                        ["problems"] = problems.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    });
            }

            PublishStage(OperationStage.Committing, instanceId, requests.Count, requests.Count, 0, 0, progress);
            foreach (var entry in transfer)
            {
                cancellationToken.ThrowIfCancellationRequested();
                commit.Place(entry.Path, stagingDirectory);
            }

            foreach (var entry in diff.Removed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                commit.Park(entry.Path);
            }

            var stored = await _store.SaveAsync(instanceDirectory, newManifest, cancellationToken)
                .ConfigureAwait(false);

            commit.Cleanup();
            DeleteQuietly(stagingDirectory);

            PublishStage(OperationStage.Completed, instanceId, requests.Count, requests.Count, stored.TotalSize, stored.TotalSize, progress);
            _events.Publish(new InstanceUpdatedEvent
            {
                InstanceId = instanceId,
                AddedCount = diff.Added.Count,
                RemovedCount = diff.Removed.Count,
                ChangedCount = diff.Changed.Count,
            });

            _log.Info(
                "update",
                $"Instancia {instanceId} atualizada: {diff.Added.Count} novo(s), {diff.Changed.Count} alterado(s), {diff.Removed.Count} removido(s).");

            return stored;
        }
        catch (OperationCanceledException)
        {
            // Cancelamento nao e falha: desfaz o commit pela metade e some com o
            // staging, sem publicar erro para a UI.
            commit.Rollback();
            DeleteQuietly(stagingDirectory);
            PublishStage(OperationStage.RolledBack, instanceId, 0, 0, 0, 0, progress);
            _log.Info("update", $"Atualizacao de {instanceId} cancelada; rollback aplicado.");
            throw;
        }
        catch (Exception exception)
        {
            commit.Rollback();
            DeleteQuietly(stagingDirectory);

            var mapped = LauncherException.From(exception, "update");
            PublishStage(OperationStage.RolledBack, instanceId, 0, 0, 0, 0, progress);
            _events.Publish(new LauncherErrorEvent
            {
                InstanceId = instanceId,
                Code = mapped.Code,
                Message = mapped.Message,
                Retryable = mapped.Retryable,
                Operation = "update",
            });

            _log.Warning(
                "update",
                $"Atualizacao de {instanceId} falhou e foi revertida: {mapped.Code}");

            throw mapped;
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
            if (string.IsNullOrWhiteSpace(entry.Url))
            {
                if (entry.IsRequired)
                {
                    throw new LauncherException(
                        LauncherErrorCode.FileMissing,
                        $"Manifest novo nao declara origem para '{entry.Path}'; atualizacao precisa de URL.",
                        new Dictionary<string, string> { ["file"] = entry.Path });
                }

                continue;
            }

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
            _log.Warning("update", $"Staging nao pôde ser limpo ({directory}): {exception.Message}");
        }
    }

    private void PublishStage(
        OperationStage stage,
        string instanceId,
        int filesCompleted,
        int filesTotal,
        long bytesCompleted,
        long bytesTotal,
        IProgress<UpdateProgressEvent>? progress,
        string? currentFile = null)
    {
        var notification = new UpdateProgressEvent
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
