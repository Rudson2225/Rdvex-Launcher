namespace RedeNerd.Launcher.Core.Abstractions.Api;

public sealed record CataloguePage<T>
{
    public required IReadOnlyList<T> Items { get; init; }

    public int Total { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 20;
}

public sealed record ModpackSearchQuery
{
    public string? Text { get; init; }

    public string? Loader { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 20;
}

public sealed record ModpackSummary
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Summary { get; init; }

    public string? Author { get; init; }

    public string? IconUrl { get; init; }

    public long DownloadCount { get; init; }

    public IReadOnlyList<string> Categories { get; init; } = [];
}

public sealed record ModpackDetail
{
    public required ModpackSummary Summary { get; init; }

    public string? Description { get; init; }

    public string? HomepageUrl { get; init; }
}

public sealed record ModpackVersionSummary
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string MinecraftVersion { get; init; } = string.Empty;

    public string Loader { get; init; } = "vanilla";

    public string? LoaderVersion { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }

    public bool IsRecommended { get; init; }

    public long FileSizeBytes { get; init; }
}

public sealed record NewsItem
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string? Summary { get; init; }

    public string? Body { get; init; }

    public string? ImageUrl { get; init; }

    public string? Url { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }
}

public sealed record GameServerInfo
{
    public required string Name { get; init; }

    public required string Address { get; init; }

    public int? Port { get; init; }

    public string? Motd { get; init; }

    public int? PlayersOnline { get; init; }

    public int? PlayersMax { get; init; }

    public bool IsOnline { get; init; }
}

public sealed record CommunityLink
{
    public required string Platform { get; init; }

    public required string Label { get; init; }

    public required string Url { get; init; }
}
