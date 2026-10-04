using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Instances;

/// <summary>
/// Describes a mod loader that can be installed into an instance, exactly as
/// ARCHITECTURE §7.3 demands it: the metadata comes from the loader's own
/// published catalogue, the bytes come through the production download engine,
/// and the digest is checked before anything lands in the instance.
/// </summary>
public sealed record ModLoaderRelease
{
    /// <summary>The loader this release belongs to: fabric, forge, neoforge, quilt.</summary>
    public required string LoaderId { get; init; }

    /// <summary>The Minecraft version this release targets.</summary>
    public required string MinecraftVersion { get; init; }

    /// <summary>The loader version (e.g. 0.19.5, 47.2.0).</summary>
    public required string LoaderVersion { get; init; }

    /// <summary>Minimum Java major the loader needs to run (8, 17, 21…).</summary>
    public required int MinimumJavaMajor { get; init; }

    /// <summary>Every file that must be fetched to install this loader.</summary>
    public required IReadOnlyList<ModpackFile> Files { get; init; }

    /// <summary>Libraries that participate in the game classpath, maven path form.</summary>
    public required IReadOnlyList<string> ClasspathLibraries { get; init; }

    /// <summary>The Java main class the launcher must start for this loader.</summary>
    public required string MainClass { get; init; }
}

/// <summary>
/// The outcome of preparing a loader for an instance: which files landed, what
/// the launch flow must use, and which runtime the loader needs.
/// </summary>
public sealed record ModLoaderInstallation
{
    public required string InstanceId { get; init; }

    public required ModLoaderRelease Release { get; init; }

    /// <summary>Manifest-relative paths installed into the instance, for verification.</summary>
    public required IReadOnlyList<string> InstalledPaths { get; init; }

    /// <summary>SHA-512 of each installed file, keyed by manifest-relative path.</summary>
    public required IReadOnlyDictionary<string, string> Sha512ByPath { get; init; }
}

/// <summary>
/// Catalogue of real, published mod loader releases. Every fact here is
/// observable: a version either exists upstream or it does not, and the engine
/// can say so in plain language instead of failing silently.
/// </summary>
public interface IModLoaderCatalogue
{
    /// <summary>Whether this catalogue knows the given loader id.</summary>
    bool KnowsLoader(string loaderId);

    /// <summary>Recommended (newest stable) release for a loader + Minecraft version.</summary>
    /// <returns>The recommended release, or null when no release exists upstream.</returns>
    Task<ModLoaderRelease?> GetRecommendedAsync(
        string loaderId,
        string minecraftVersion,
        CancellationToken cancellationToken = default);

    /// <summary>Resolves an exact loader version from upstream.</summary>
    /// <returns>The release, or null when that version does not exist upstream.</returns>
    Task<ModLoaderRelease?> GetReleaseAsync(
        string loaderId,
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Installs a published mod loader into an instance, through the production
/// download engine and under the transactional guarantees of FASE 5/6: bytes are
/// verified before they move, and a failure leaves the instance untouched.
/// </summary>
public interface IModLoaderInstaller
{
    /// <summary>True for ids this installer can prepare: fabric, forge, neoforge, quilt.</summary>
    bool CanPrepare(string loaderId);

    /// <summary>Installs the release into the instance's libraries/ tree.</summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the release declares no files, a file has no URL, or the
    /// download fails. The instance is left untouched: bytes land through the
    /// transactional download engine, never by partial writes.
    /// </exception>
    Task<ModLoaderInstallation> InstallAsync(
        string instanceId,
        ModLoaderRelease release,
        string destinationRoot,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken = default);
}
