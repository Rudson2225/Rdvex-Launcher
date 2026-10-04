namespace RedeNerd.Domain.Modpacks;

/// <summary>
/// A modpack as the rest of the system understands it, regardless of provider.
///
/// The shape is fixed by ARCHITECTURE.md §4: Id, Source,
/// ExternalProjectId, Slug, Name, Description, Author, Icon, License,
/// MinecraftVersions, Loaders, Website, SourceUrl. Nothing here is
/// provider-specific, and nothing provider-specific is allowed to be added —
/// provider payloads belong in Infrastructure, not in this record.
/// </summary>
public sealed record ModpackProject
{
    public required ModpackId Id { get; init; }

    public required string Name { get; init; }

    public string? Slug { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<ModpackAuthor> Authors { get; init; } = [];

    public string? IconUrl { get; init; }

    public ModpackLicense? License { get; init; }

    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    public IReadOnlyList<ModpackLoader> Loaders { get; init; } = [];

    public string? WebsiteUrl { get; init; }

    public string? SourceUrl { get; init; }

    public IReadOnlyList<ModpackCategory> Categories { get; init; } = [];

    public long DownloadCount { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public bool IsNetworkOwned => Id.Source == ModpackSource.Network;

    /// <summary>Lowest version across the list, for coarse "requires 1.21+" style labels.</summary>
    public string? PrimaryMinecraftVersion =>
        MinecraftVersions.OrderByDescending(static v => v, StringComparer.Ordinal).FirstOrDefault();
}

/// <summary>
/// An immutable, installable snapshot of a modpack. Versions are never mutated:
/// an update produces a new record, which is what lets the instance manifest
/// remain a truthful statement about what is on disk.
/// </summary>
public sealed record ModpackVersion
{
    public required ModpackId ProjectId { get; init; }

    public required string ExternalVersionId { get; init; }

    public required string Name { get; init; }

    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    public IReadOnlyList<ModpackLoader> Loaders { get; init; } = [];

    public ReleaseType ReleaseType { get; init; } = ReleaseType.Unknown;

    public DateTimeOffset? PublishedAt { get; init; }

    public string? Changelog { get; init; }

    public IReadOnlyList<ModpackFile> Files { get; init; } = [];

    public IReadOnlyList<ModpackDependency> Dependencies { get; init; } = [];

    public string? LoaderVersion { get; init; }

    public long TotalSize => Files.Sum(static f => f.Size);

    public bool IsRecommended => ReleaseType == ReleaseType.Release;
}
