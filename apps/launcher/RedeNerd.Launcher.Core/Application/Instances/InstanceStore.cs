using System.Text;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Application.Manifests;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Instances;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Core.Application.Instances;

/// <summary>
/// Acesso ao <c>instance.json</c> e a arvore de instancias.
///
/// <para>
/// Escrita atomica (temp + flush + move): um manifest truncado e detectado pelo
/// proprio <see cref="LauncherManifest.ContentHash"/> na leitura seguinte, e um
/// crash no meio da gravacao deixa o manifest anterior, nao um meio-termo.
/// </para>
/// </summary>
public sealed class InstanceStore
{
    private readonly IFileSystem _fileSystem;
    private readonly ManifestService _manifests;
    private readonly ILauncherLog _log;

    public InstanceStore(
        IPathProvider paths,
        IFileSystem fileSystem,
        ManifestService manifests,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(manifests);

        Paths = paths;
        _fileSystem = fileSystem;
        _manifests = manifests;
        _log = log ?? NullLauncherLog.Instance;
    }

    public IPathProvider Paths { get; }

    public string GetInstanceDirectory(string instanceId) => Paths.GetInstanceDirectory(instanceId);

    public bool Exists(string instanceId)
    {
        var directory = Paths.GetInstanceDirectory(instanceId);
        return _fileSystem.FileExists(InstanceLayout.GetManifestPath(directory));
    }

    /// <summary>Nulo quando a instancia nao existe; <see cref="LauncherErrorCode.ManifestInvalid"/> quando existe mas esta ilegivel.</summary>
    public async Task<LauncherManifest?> FindAsync(string instanceId, CancellationToken cancellationToken)
    {
        InstanceIdRule.EnsureValid(instanceId);
        var directory = Paths.GetInstanceDirectory(instanceId);
        var manifestPath = InstanceLayout.GetManifestPath(directory);

        if (!_fileSystem.FileExists(manifestPath))
        {
            return null;
        }

        var json = await _fileSystem.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        var manifest = _manifests.Parse(json);

        if (!string.IsNullOrWhiteSpace(manifest.ContentHash) && !_manifests.VerifyContentHash(manifest))
        {
            throw new LauncherException(
                LauncherErrorCode.ManifestInvalid,
                $"instance.json de '{instanceId}' nao bate com o proprio ContentHash (arquivo adulterado ou truncado).",
                new Dictionary<string, string> { ["instanceId"] = instanceId });
        }

        return manifest;
    }

    public async Task<LauncherManifest> GetRequiredAsync(string instanceId, CancellationToken cancellationToken)
    {
        var manifest = await FindAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            throw new LauncherException(
                LauncherErrorCode.NotFound,
                $"Instancia '{instanceId}' nao existe.",
                new Dictionary<string, string> { ["instanceId"] = instanceId });
        }

        return manifest;
    }

    /// <summary>
    /// Lista instaladas. Instancia com manifest ilegivel nao derruba a lista:
    /// vira warning no log e some da UI (o jogador ainda pode reinstall),
    /// porque uma entrada quebrada nao pode esconder as saudaveis.
    /// </summary>
    public async Task<IReadOnlyList<LauncherManifest>> ListAsync(CancellationToken cancellationToken)
    {
        if (!_fileSystem.DirectoryExists(Paths.InstancesDirectory))
        {
            return [];
        }

        var manifests = new List<LauncherManifest>();
        foreach (var directory in _fileSystem.EnumerateDirectories(Paths.InstancesDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = Path.GetFileName(directory);
            if (name.StartsWith('.'))
            {
                continue;
            }

            if (!_fileSystem.FileExists(InstanceLayout.GetManifestPath(directory)))
            {
                continue;
            }

            try
            {
                var manifest = await FindAsync(name, cancellationToken).ConfigureAwait(false);
                if (manifest is not null)
                {
                    manifests.Add(manifest);
                }
            }
            catch (LauncherException exception)
            {
                _log.Warning(
                    "instances",
                    $"Instancia com manifest ilegivel ignorada na listagem: {name} ({exception.Code})");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _log.Warning("instances", $"Instancia ilegivel ignorada na listagem: {name} ({exception.GetType().Name})");
            }
        }

        return manifests
            .OrderBy(static manifest => manifest.InstanceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Grava canonicoamente e devolve o manifest efetivamente armazenado (com ContentHash).</summary>
    public async Task<LauncherManifest> SaveAsync(string instanceDirectory, LauncherManifest manifest, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);
        ArgumentNullException.ThrowIfNull(manifest);

        var stored = _manifests.WithContentHash(manifest);
        var manifestPath = InstanceLayout.GetManifestPath(instanceDirectory);
        var tempPath = manifestPath + ".tmp";
        var payload = _manifests.Serialize(stored);

        _fileSystem.CreateDirectory(instanceDirectory);
        await using (var stream = _fileSystem.OpenCreate(tempPath))
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            _fileSystem.FlushToDisk(stream);
        }

        _fileSystem.MoveFile(tempPath, manifestPath, overwrite: true);
        return stored;
    }
}
