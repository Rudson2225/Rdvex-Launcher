namespace RedeNerd.Application.DownloadEngine;

/// <summary>
/// A snapshot of what the queue looks like right now.
///
/// A record with all-required members on purpose: a count that silently defaulted to
/// zero would render as "nothing pending, nothing running" on a screen that is about
/// to tell a user their download is idle while it is not.
/// </summary>
public sealed record DownloadStatistics
{
    /// <summary>Items waiting for a worker.</summary>
    public required int PendingCount { get; init; }

    /// <summary>Items currently transferring.</summary>
    public required int DownloadingCount { get; init; }

    /// <summary>Items that arrived and verified.</summary>
    public required int CompletedCount { get; init; }

    /// <summary>Items that failed.</summary>
    public required int FailedCount { get; init; }

    /// <summary>Items paused by the user.</summary>
    public required int PausedCount { get; init; }

    /// <summary>Bytes transferred so far, across everything completed.</summary>
    public required long TotalBytesDownloaded { get; init; }

    /// <summary>Current transfer rate, in bytes per second.</summary>
    public required double CurrentSpeedBytesPerSecond { get; init; }
}