namespace RedeNerd.Domain.Modpacks;

public enum ModpackSortOrder
{
    Relevance = 0,
    Popularity = 1,
    RecentlyUpdated = 2,
    NameAscending = 3,
}

public sealed record ModpackSearchRequest
{
    public string? Query { get; init; }

    public IReadOnlyList<ModpackSource> Sources { get; init; } = [];

    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    public IReadOnlyList<ModpackLoader> Loaders { get; init; } = [];

    public IReadOnlyList<string> Categories { get; init; } = [];

    public ModpackSortOrder SortOrder { get; init; } = ModpackSortOrder.Relevance;

    public int Page { get; init; }

    public int PageSize { get; init; } = 30;

    public int Offset => Page * PageSize;

    public static ModpackSearchRequest Create(
        string? query = null,
        int page = 0,
        int pageSize = 30) => new()
        {
            Query = query,
            Page = page < 0 ? 0 : page,
            PageSize = Math.Clamp(pageSize, 1, 100),
        };
}

public sealed record ModpackSearchItem
{
    public required ModpackProject Project { get; init; }

    public string? LatestVersionName { get; init; }

    public string? LatestVersionId { get; init; }

    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    public IReadOnlyList<ModpackLoader> Loaders { get; init; } = [];

    public DateTimeOffset? UpdatedAt { get; init; }

    public long DownloadCount { get; init; }

    public string? IconUrl { get; init; }

    public double Score { get; init; }
}

public sealed record ModpackSearchResult
{
    public IReadOnlyList<ModpackSearchItem> Items { get; init; } = [];

    public int TotalHits { get; init; }

    public int Page { get; init; }

    public int PageSize { get; init; }

    public bool HasMore => (long)(Page + 1) * PageSize < TotalHits;

    public static ModpackSearchResult Empty { get; } = new();
}
