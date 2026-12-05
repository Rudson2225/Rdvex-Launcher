using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Paths;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Verificador de instancia: compara o manifest com o disco e devolve a
/// verdade, sem consertar nada.
///
/// <para>
/// Pasta protegida nunca entra na conta — <c>saves/</c> nao esta no manifest e,
/// mesmo que estivesse, seria ignorado em silencio aqui. Verificacao e leitura;
/// escrever em dado do jogador nao e papel desta classe.
/// </para>
/// </summary>
public sealed class InstanceVerifier
{
    private readonly InstanceStore _store;
    private readonly IFileSystem _fileSystem;
    private readonly IHashVerifier _hashVerifier;
    private readonly ILauncherEventBus _events;
    private readonly ILauncherLog _log;

    public InstanceVerifier(
        InstanceStore store,
        IFileSystem fileSystem,
        IHashVerifier hashVerifier,
        ILauncherEventBus events,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        ArgumentNullException.ThrowIfNull(events);

        _store = store;
        _fileSystem = fileSystem;
        _hashVerifier = hashVerifier;
        _events = events;
        _log = log ?? NullLauncherLog.Instance;
    }

    public async Task<InstanceVerificationReport> VerifyAsync(
        string instanceId,
        VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new VerificationOptions();

        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var instanceDirectory = _store.GetInstanceDirectory(instanceId);
        var results = new List<InstanceFileVerification>(manifest.Files.Count);

        foreach (var entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await VerifyFileAsync(instanceDirectory, entry, options.VerifyHashes, cancellationToken)
                .ConfigureAwait(false));
        }

        var unexpected = options.ComputeUnexpectedFiles
            ? FindUnexpectedFiles(instanceDirectory, manifest)
            : new List<string>();

        var report = new InstanceVerificationReport
        {
            InstanceId = instanceId,
            Files = results,
            UnexpectedFiles = unexpected,
        };

        _events.Publish(new InstanceVerifiedEvent
        {
            InstanceId = instanceId,
            CheckedCount = report.CheckedCount,
            ProblemCount = report.RepairableCount,
            IsHealthy = report.IsHealthy,
        });

        if (!report.IsHealthy)
        {
            _log.Info(
                "verify",
                $"Instancia {instanceId}: {report.RepairableCount} arquivo(s) precisam de reparo.",
                new Dictionary<string, object?> { ["instanceId"] = instanceId, ["problems"] = report.RepairableCount });
        }

        return report;
    }

    private async Task<InstanceFileVerification> VerifyFileAsync(
        string instanceDirectory,
        Domain.Manifest.ManifestFileEntry entry,
        bool verifyHashes,
        CancellationToken cancellationToken)
    {
        if (ProtectedPaths.IsProtected(entry.Path))
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = FileVerificationVerdict.Skipped,
                ExpectedSize = entry.Size,
                Detail = "caminho protegido",
            };
        }

        string fullPath;
        try
        {
            fullPath = InstanceLayout.ResolveFile(instanceDirectory, entry.Path);
        }
        catch (Domain.Errors.LauncherException exception)
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = FileVerificationVerdict.Unreadable,
                ExpectedSize = entry.Size,
                Detail = exception.Message,
            };
        }

        if (!_fileSystem.FileExists(fullPath))
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = entry.IsRequired ? FileVerificationVerdict.Missing : FileVerificationVerdict.Skipped,
                ExpectedSize = entry.Size,
                Detail = entry.IsRequired ? "ausente" : "opcional ausente",
            };
        }

        long length;
        try
        {
            length = _fileSystem.GetFileLength(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = FileVerificationVerdict.Unreadable,
                ExpectedSize = entry.Size,
                Detail = exception.Message,
            };
        }

        if (entry.Size > 0 && length != entry.Size)
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = FileVerificationVerdict.SizeMismatch,
                ActualSize = length,
                ExpectedSize = entry.Size,
                Detail = $"tamanho {length}, esperado {entry.Size}",
            };
        }

        var expectedHash = entry.StrongestHash;
        if (!verifyHashes || expectedHash is null)
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = FileVerificationVerdict.Ok,
                ActualSize = length,
                ExpectedSize = entry.Size,
            };
        }

        try
        {
            await using var stream = _fileSystem.OpenRead(fullPath);
            var actual = await _hashVerifier.ComputeAsync(stream, expectedHash.Value.Algorithm, cancellationToken)
                .ConfigureAwait(false);

            return actual.Hex.Equals(expectedHash.Value.Hex, StringComparison.Ordinal)
                ? new InstanceFileVerification
                {
                    Path = entry.Path,
                    Verdict = FileVerificationVerdict.Ok,
                    ActualSize = length,
                    ExpectedSize = entry.Size,
                }
                : new InstanceFileVerification
                {
                    Path = entry.Path,
                    Verdict = FileVerificationVerdict.HashMismatch,
                    ActualSize = length,
                    ExpectedSize = entry.Size,
                    Detail = $"hash {actual} != {expectedHash.Value}",
                };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new InstanceFileVerification
            {
                Path = entry.Path,
                Verdict = FileVerificationVerdict.Unreadable,
                ActualSize = length,
                ExpectedSize = entry.Size,
                Detail = exception.Message,
            };
        }
    }

    /// <summary>
    /// Arquivos do disco que o manifest nao declara, ignorando tudo que e dado do
    /// jogador. Desligado por padrao: varrer a instancia inteira e IO que a UI
    /// rapida nao deve pagar.
    /// </summary>
    private List<string> FindUnexpectedFiles(string instanceDirectory, Domain.Manifest.LauncherManifest manifest)
    {
        var expected = manifest.Files
            .Select(static entry => entry.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var unexpected = new List<string>();
        var root = Path.GetFullPath(instanceDirectory);

        foreach (var file in _fileSystem.EnumerateFiles(root, "*", recursive: true))
        {
            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Equals(InstanceLayout.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                relative.Equals(InstanceLayout.LockFileName, StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith(InstanceLayout.InternalDirectoryName + "/", StringComparison.OrdinalIgnoreCase) ||
                ProtectedPaths.IsProtected(relative))
            {
                continue;
            }

            if (!expected.Contains(relative))
            {
                unexpected.Add(relative);
            }
        }

        return unexpected;
    }
}
