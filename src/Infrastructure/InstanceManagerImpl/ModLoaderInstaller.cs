using System.Text.Json;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// Installs a published mod loader into an instance, through the production
/// download engine and nowhere else. Every byte is hash-checked before it
/// moves: <c>PrepareLoaderAsync</c> never places an unverified file, and a
/// failed install leaves the instance untouched — the same transactional
/// guarantees as mods, modpacks and repair (FASE 5/6).
/// </summary>
public sealed class ModLoaderInstaller : IModLoaderInstaller
{
    private readonly IDownloadManager _downloadManager;
    private readonly IFileSystem _fileSystem;
    private readonly IHashService _hashService;
    private readonly ILogger<ModLoaderInstaller> _logger;

    public ModLoaderInstaller(
        IDownloadManager downloadManager,
        IFileSystem fileSystem,
        IHashService hashService,
        ILogger<ModLoaderInstaller> logger)
    {
        _downloadManager = downloadManager;
        _fileSystem = fileSystem;
        _hashService = hashService;
        _logger = logger;
    }

    public bool CanPrepare(string loaderId) =>
        ModpackLoaders.Parse(loaderId) is ModpackLoader.Fabric or ModpackLoader.Forge
            or ModpackLoader.NeoForge or ModpackLoader.Quilt;

    public async Task<ModLoaderInstallation> InstallAsync(
        string instanceId,
        ModLoaderRelease release,
        string destinationRoot,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationRoot);

        if (release.Files.Count == 0)
        {
            throw new InvalidOperationException(
                $"O loader {release.LoaderId} {release.LoaderVersion} não declarou nenhum arquivo para o Minecraft {release.MinecraftVersion}.");
        }

        var plan = new DownloadPlan
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, $"loader/{release.LoaderId}-{release.LoaderVersion}", release.LoaderId),
            VersionId = release.LoaderVersion,
            Items = release.Files.Select(static f => new DownloadItem
            {
                Path = f.Path,
                Url = f.DownloadUrl ?? throw new InvalidOperationException($"O ficheiro {f.Path} não tem URL de download."),
                Mirrors = f.Mirrors,
                Size = f.Size,
                Hashes = f.Hashes,
                Priority = DownloadPriority.Interactive,
            }).ToList(),
        };

        var ok = await _downloadManager.DownloadAsync(plan, destinationRoot, progress, cancellationToken);
        if (!ok)
        {
            throw new InvalidOperationException(
                $"O download do loader {release.LoaderId} {release.LoaderVersion} falhou — veja os logs para detalhes.");
        }

        var installed = new List<string>();
        var digests = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var item in plan.Items)
        {
            var diskPath = Path.Combine(destinationRoot, item.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!_fileSystem.FileExists(diskPath))
            {
                throw new InvalidOperationException(
                    $"O download do loader {release.LoaderId} sinalizou sucesso, mas {item.Path} não está no destino.");
            }

            await using var stream = _fileSystem.OpenRead(diskPath);
            var sha512 = await _hashService.ComputeSha512Async(stream, cancellationToken);
            installed.Add(item.Path);
            digests[item.Path] = sha512;
        }

        _logger.LogInformation(
            "Loader {Loader} {Version} instalado em {InstanceId} ({Count} ficheiros)",
            release.LoaderId, release.LoaderVersion, instanceId, installed.Count);

        // Record what launch must use: the main class and, for repair, which
        // files the loader owns. Vanilla has no loader.json, so repair ignores
        // its absence — it only exists for loader-backed instances.
        var minecraftDir = Path.Combine(destinationRoot, ".minecraft");
        _fileSystem.CreateDirectory(minecraftDir);
        var profilePath = Path.Combine(minecraftDir, "loader.json");

        var profileJson = JsonSerializer.Serialize(new
        {
            loader = release.LoaderId,
            loaderVersion = release.LoaderVersion,
            minecraftVersion = release.MinecraftVersion,
            mainClass = release.MainClass,
            minimumJavaMajor = release.MinimumJavaMajor,
            libraries = release.ClasspathLibraries,
            installedAt = DateTimeOffset.UtcNow,
        });
        await _fileSystem.WriteAllTextAsync(profilePath, profileJson, cancellationToken);

        return new ModLoaderInstallation
        {
            InstanceId = instanceId,
            Release = release,
            InstalledPaths = installed,
            Sha512ByPath = digests,
        };
    }
}
