using System.Globalization;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Application.Instances;

public sealed record InstallRequest
{
    public required LauncherManifest Manifest { get; init; }

    /// <summary>
    /// Permite instalar por cima de uma instancia existente. A antiga so sai do
    /// caminho depois que a nova esta validada, e fica guardada ate o fim do
    /// commit — falha no meio devolve a original byte a byte.
    /// </summary>
    public bool OverwriteExisting { get; init; }
}

/// <summary>
/// Instalacao transacional.
///
/// <code>
/// validar → baixar (staging) → verificar hashes → gravar manifest (staging)
///        → commit (rename do staging para a instancia final)
/// falha → staging descartado; instancia existente intacta
/// </code>
///
/// <para>
/// Nada toca o caminho final antes do commit: a instancia que ja funcionava so
/// sai de cena quando a nova esta completa e verificada, e volta se o commit
/// falhar. Cancelamento no meio tem o mesmo caminho de rollback que um erro.
/// </para>
/// </summary>
public sealed class InstanceInstaller
{
    private readonly IPathProvider _paths;
    private readonly IFileSystem _fileSystem;
    private readonly IDownloadManager _downloads;
    private readonly IHashVerifier _hashVerifier;
    private readonly InstanceStore _store;
    private readonly ManifestService _manifests;
    private readonly ILauncherEventBus _events;
    private readonly ILauncherLog _log;
    private readonly FileBatchVerifier _stagingVerifier;

    public InstanceInstaller(
        IPathProvider paths,
        IFileSystem fileSystem,
        IDownloadManager downloads,
        IHashVerifier hashVerifier,
        InstanceStore store,
        ManifestService manifests,
        ILauncherEventBus events,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(events);

        _paths = paths;
        _fileSystem = fileSystem;
        _downloads = downloads;
        _hashVerifier = hashVerifier;
        _store = store;
        _manifests = manifests;
        _events = events;
        _log = log ?? NullLauncherLog.Instance;
        _stagingVerifier = new FileBatchVerifier(fileSystem, hashVerifier);
    }

    public async Task<LauncherManifest> InstallAsync(
        InstallRequest request,
        IProgress<InstallProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var manifest = request.Manifest;
        _manifests.EnsureValid(manifest);
        InstanceIdRule.EnsureValid(manifest.InstanceId);

        var instanceDirectory = _paths.GetInstanceDirectory(manifest.InstanceId);
        var stagingDirectory = _paths.GetStagingDirectory(manifest.InstanceId);
        string? parkedDirectory = null;

        PublishStage(OperationStage.Validating, manifest, 0, 0, 0, 0, progress);

        try
        {
            if (_fileSystem.DirectoryExists(stagingDirectory))
            {
                _fileSystem.DeleteDirectory(stagingDirectory, recursive: true);
            }

            _fileSystem.CreateDirectory(stagingDirectory);

            if (_fileSystem.DirectoryExists(instanceDirectory))
            {
                if (!request.OverwriteExisting)
                {
                    throw new LauncherException(
                        LauncherErrorCode.InvalidState,
                        $"Instancia '{manifest.InstanceId}' ja existe.",
                        new Dictionary<string, string> { ["instanceId"] = manifest.InstanceId });
                }

                parkedDirectory = stagingDirectory + ".previous";
                if (_fileSystem.DirectoryExists(parkedDirectory))
                {
                    _fileSystem.DeleteDirectory(parkedDirectory, recursive: true);
                }

                _fileSystem.MoveDirectory(instanceDirectory, parkedDirectory);
                _log.Info("install", $"Instancia anterior guardada para rollback: {manifest.InstanceId}");
            }

            var downloadRequests = BuildDownloadRequests(manifest, stagingDirectory);
            PublishStage(OperationStage.Downloading, manifest, 0, downloadRequests.Count, 0, 0, progress);

            var downloadProgress = new SynchronousProgress<DownloadProgressReport>(report =>
            {
                PublishStage(
                    OperationStage.Downloading,
                    manifest,
                    report.FilesCompleted,
                    report.FilesTotal,
                    report.BytesCompleted,
                    report.BytesTotal,
                    progress,
                    report.CurrentFile);
            });

            var downloadResult = await _downloads.DownloadAsync(
                    new DownloadBatchRequest { Requests = downloadRequests },
                    downloadProgress,
                    cancellationToken)
                .ConfigureAwait(false);

            if (!downloadResult.AllSucceeded)
            {
                var failure = downloadResult.Failures[0];
                throw new LauncherException(
                    failure.ErrorCode ?? LauncherErrorCode.Unknown,
                    $"Instalacao interrompida ao baixar '{failure.Request.DisplayName ?? failure.Request.Url}': {failure.ErrorMessage}",
                    new Dictionary<string, string>
                    {
                        ["instanceId"] = manifest.InstanceId,
                        ["file"] = failure.Request.DisplayName ?? string.Empty,
                    });
            }

            PublishStage(OperationStage.Verifying, manifest, downloadRequests.Count, downloadRequests.Count, 0, 0, progress);
            await VerifyStagingAsync(manifest, stagingDirectory, cancellationToken).ConfigureAwait(false);

            PublishStage(OperationStage.Staging, manifest, downloadRequests.Count, downloadRequests.Count, 0, 0, progress);
            var stored = await _store.SaveAsync(stagingDirectory, manifest, cancellationToken).ConfigureAwait(false);
            await EnsureRoundTripAsync(stagingDirectory, cancellationToken).ConfigureAwait(false);

            PublishStage(OperationStage.Committing, manifest, downloadRequests.Count, downloadRequests.Count, 0, 0, progress);
            _fileSystem.MoveDirectory(stagingDirectory, instanceDirectory);

            if (parkedDirectory is not null && _fileSystem.DirectoryExists(parkedDirectory))
            {
                _fileSystem.DeleteDirectory(parkedDirectory, recursive: true);
            }

            PublishStage(OperationStage.Completed, manifest, downloadRequests.Count, downloadRequests.Count, stored.TotalSize, stored.TotalSize, progress);
            _events.Publish(new InstanceInstalledEvent
            {
                InstanceId = manifest.InstanceId,
                InstanceName = manifest.InstanceName,
                FileCount = stored.FileCount,
                TotalSize = stored.TotalSize,
            });

            _log.Info(
                "install",
                $"Instancia {manifest.InstanceId} instalada com {stored.FileCount} arquivo(s).");

            return stored;
        }
        catch (OperationCanceledException)
        {
            // Cancelamento nao e falha: desfaz o que a instalacao tocou e devolve o
            // controle a quem cancelou, sem evento de erro para a UI.
            Rollback(stagingDirectory, parkedDirectory, instanceDirectory);
            PublishStage(OperationStage.RolledBack, manifest, 0, 0, 0, 0, progress);
            _log.Info("install", $"Instalacao de {manifest.InstanceId} cancelada; rollback aplicado.");
            throw;
        }
        catch (Exception exception)
        {
            Rollback(stagingDirectory, parkedDirectory, instanceDirectory);

            var mapped = LauncherException.From(exception, "install");
            PublishStage(OperationStage.RolledBack, manifest, 0, 0, 0, 0, progress);
            _events.Publish(new LauncherErrorEvent
            {
                InstanceId = manifest.InstanceId,
                Code = mapped.Code,
                Message = mapped.Message,
                Retryable = mapped.Retryable,
                Operation = "install",
            });

            _log.Warning(
                "install",
                $"Instalacao de {manifest.InstanceId} falhou e foi revertida: {mapped.Code}");

            throw mapped;
        }
    }

    private static List<DownloadRequest> BuildDownloadRequests(LauncherManifest manifest, string stagingDirectory)
    {
        var requests = new List<DownloadRequest>(manifest.Files.Count);

        foreach (var entry in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(entry.Url))
            {
                if (entry.IsRequired)
                {
                    // Obrigatorio sem origem: a instalacao ficaria incompleta sem
                    // aviso. Recusar agora e melhor do que entregar instancia quebrada.
                    throw new LauncherException(
                        LauncherErrorCode.FileMissing,
                        $"Instalacao nova exige origem para '{entry.Path}', mas o manifest nao declara URL.",
                        new Dictionary<string, string>
                        {
                            ["instanceId"] = manifest.InstanceId,
                            ["file"] = entry.Path,
                        });
                }

                // Opcional sem origem e fornecido pelo usuario: nao ha o que baixar.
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

    private async Task VerifyStagingAsync(LauncherManifest manifest, string stagingDirectory, CancellationToken cancellationToken)
    {
        var problems = await _stagingVerifier
            .VerifyAsync(stagingDirectory, manifest.Files, verifyHashes: true, cancellationToken)
            .ConfigureAwait(false);

        if (problems.Count > 0)
        {
            var code = problems.Any(static problem => problem.EndsWith("ausente", StringComparison.Ordinal))
                ? LauncherErrorCode.FileMissing
                : LauncherErrorCode.HashMismatch;

            throw new LauncherException(
                code,
                $"Verificacao do staging falhou: {string.Join("; ", problems)}",
                new Dictionary<string, string>
                {
                    ["instanceId"] = manifest.InstanceId,
                    ["problems"] = problems.Count.ToString(CultureInfo.InvariantCulture),
                });
        }
    }

    private async Task EnsureRoundTripAsync(string stagingDirectory, CancellationToken cancellationToken)
    {
        var manifestPath = InstanceLayout.GetManifestPath(stagingDirectory);
        var json = await _fileSystem.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);

        var parsed = _manifests.Parse(json);
        _manifests.EnsureValid(parsed, requireContentHash: true);
    }

    private void Rollback(string stagingDirectory, string? parkedDirectory, string instanceDirectory)
    {
        try
        {
            if (_fileSystem.DirectoryExists(stagingDirectory))
            {
                _fileSystem.DeleteDirectory(stagingDirectory, recursive: true);
            }

            if (parkedDirectory is not null && _fileSystem.DirectoryExists(parkedDirectory))
            {
                if (_fileSystem.DirectoryExists(instanceDirectory))
                {
                    _fileSystem.DeleteDirectory(instanceDirectory, recursive: true);
                }

                _fileSystem.MoveDirectory(parkedDirectory, instanceDirectory);
                _log.Info("install", "Instancia original restaurada apos falha.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // O rollback proprio nao pode mascarar o erro original: o log leva o
            // problema, e o parked directory continua em disco para recuperacao manual.
            _log.Error("install", $"Rollback incompleto: {exception.Message}", exception);
        }
    }

    private void PublishStage(
        OperationStage stage,
        LauncherManifest manifest,
        int filesCompleted,
        int filesTotal,
        long bytesCompleted,
        long bytesTotal,
        IProgress<InstallProgressEvent>? progress,
        string? currentFile = null)
    {
        var notification = new InstallProgressEvent
        {
            InstanceId = manifest.InstanceId,
            InstanceName = manifest.InstanceName,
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
