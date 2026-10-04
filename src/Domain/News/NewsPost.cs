namespace RedeNerd.Domain.News;

public enum NewsStatus
{
    Draft = 0,
    Scheduled = 1,
    Published = 2,
    Archived = 3,
}

/// <summary>A news post shown on the launcher home. Managed entirely from the admin panel.</summary>
public sealed record NewsPost
{
    public required Guid Id { get; init; }

    public required string Title { get; init; }

    public string? Summary { get; init; }

    public string? Body { get; init; }

    public string? ImageUrl { get; init; }

    public NewsStatus Status { get; init; } = NewsStatus.Draft;

    public DateTimeOffset? PublishedAt { get; init; }

    public DateTimeOffset? ScheduledFor { get; init; }

    /// <summary>Pinned posts stay at the top of the feed regardless of date.</summary>
    public bool IsPinned { get; init; }

    public string? AuthorName { get; init; }

    public string? ExternalUrl { get; init; }

    public int SortOrder { get; init; }

    /// <summary>True when the post is live for a viewer at the given instant.</summary>
    public bool IsVisibleAt(DateTimeOffset now) => Status switch
    {
        NewsStatus.Published => PublishedAt is null || PublishedAt <= now,
        NewsStatus.Scheduled => ScheduledFor is not null && ScheduledFor <= now,
        _ => false,
    };
}
