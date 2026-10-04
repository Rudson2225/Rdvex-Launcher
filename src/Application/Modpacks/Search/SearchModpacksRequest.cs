using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Modpacks.Search;

public sealed record SearchModpacksRequest
{
    public string? Query { get; init; }

    public IReadOnlyList<string> Sources { get; init; } = [];

    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    public IReadOnlyList<string> Loaders { get; init; } = [];

    public IReadOnlyList<string> Categories { get; init; } = [];

    public string Sort { get; init; } = "relevance";

    public int Page { get; init; }

    public int PageSize { get; init; } = 30;
}

public enum SearchSourceStatus
{
    Ok = 0,
    Empty = 1,
    Degraded = 2,
    Unavailable = 3,
    Disabled = 4,
    RateLimited = 5,
}

public sealed record SearchSourceOutcome
{
    public required string SourceId { get; init; }

    public required string DisplayName { get; init; }

    public required SearchSourceStatus Status { get; init; }

    public int Count { get; init; }

    public int TotalHits { get; init; }

    /// <summary>Plain-language, player-safe reason. Never a stack trace or a provider payload.</summary>
    public string? Message { get; init; }

    public TimeSpan? Latency { get; init; }
}

public sealed record SearchModpacksResponse
{
    public IReadOnlyList<ModpackSearchItem> Items { get; init; } = [];

    public int TotalHits { get; init; }

    public int Page { get; init; }

    public int PageSize { get; init; }

    public bool HasMore { get; init; }

    public IReadOnlyList<SearchSourceOutcome> Sources { get; init; } = [];

    /// <summary>True when at least one requested source answered. False means the search failed.</summary>
    public bool HasAnySource { get; init; }

    public static SearchModpacksResponse Empty { get; } = new();
}
