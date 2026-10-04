namespace RedeNerd.Domain.Modpacks;

/// <summary>
/// What a provider is actually able to do. The search UI and the installer read
/// this instead of branching on provider identity, so a provider that cannot
/// supply dependencies degrades honestly rather than by crashing.
/// </summary>
[Flags]
public enum ProviderCapabilities
{
    None = 0,
    Search = 1 << 0,
    Versions = 1 << 1,
    Dependencies = 1 << 2,
    DirectDownloadUrls = 1 << 3,
    AuthoritativeHashes = 1 << 4,
    SignedManifests = 1 << 5,
    RateLimitHeaders = 1 << 6,
    Pagination = 1 << 7,
}

/// <summary>Per-provider traffic policy. 429 is an expected state, not an error.</summary>
public sealed record ProviderRateLimit
{
    public int RequestsPerMinute { get; init; } = 60;

    public int BurstCapacity { get; init; } = 10;

    /// <summary>Header carrying the server's retry hint, e.g. <c>Retry-After</c>.</summary>
    public string RetryAfterHeader { get; init; } = "Retry-After";

    public string? RequestsRemainingHeader { get; init; }

    public string? RequestsLimitHeader { get; init; }
}

/// <summary>
/// The one interface every modpack source implements.
///
/// Two consumers exist and they have genuinely different needs: the API uses this
/// to aggregate search results and mint download plans, and the launcher uses it
/// to fetch and verify bytes. Provider-specific concepts are deliberately absent —
/// there is no <c>CurseForgeFileId</c> here. An implementation maps its own
/// vocabulary into the canonical model and nothing downstream ever learns what
/// the provider actually calls things.
///
/// Adding a provider (FTB, ATLauncher, anything) means adding one implementation
/// and one configuration row. No change to Application, Api, the launcher, or the
/// admin panel.
/// </summary>
public interface IModpackProvider
{
    /// <summary>Stable configuration id, e.g. "curseforge". Matches the DB primary key.</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>
    /// Toggled from the admin panel. A disabled provider must be skipped by search
    /// and refused by direct calls rather than being removed from the composition root.
    /// </summary>
    bool IsEnabled { get; }

    ProviderCapabilities Capabilities { get; }

    ProviderRateLimit RateLimit { get; }

    Task<ModpackSearchResult> SearchAsync(
        ModpackSearchRequest request,
        CancellationToken cancellationToken);

    Task<ModpackProject?> GetProjectAsync(
        string projectId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ModpackVersion>> GetVersionsAsync(
        string projectId,
        CancellationToken cancellationToken);

    Task<ModpackVersion?> GetVersionAsync(
        string projectId,
        string versionId,
        CancellationToken cancellationToken);

    Task<DependencyResolutionResult> ResolveDependenciesAsync(
        ModpackVersion version,
        CancellationToken cancellationToken);

    Task<DownloadPlan> CreateDownloadPlanAsync(
        ModpackVersion version,
        CancellationToken cancellationToken);
}
