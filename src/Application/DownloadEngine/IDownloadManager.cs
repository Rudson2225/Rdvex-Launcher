using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.DownloadEngine;

/// <summary>
/// Runs a plan: the concurrency limit, the retry policy, and the pause and resume
/// controls.
///
/// The manager is what a caller waits on to learn whether an install can proceed. It
/// returns a bool per plan rather than per file, so "everything arrived" is a question
/// with exactly one answer at the call site.
/// </summary>
public interface IDownloadManager
{
    /// <summary>
    /// Queues a plan and waits until every one of its items reaches a terminal state.
    /// </summary>
    /// <param name="plan">The plan to fetch.</param>
    /// <param name="destinationRoot">Root the plan's relative paths resolve against.</param>
    /// <param name="progress">Optional progress sink; null when nobody is watching.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when every item completed, false when any item did not.</returns>
    Task<bool> DownloadAsync(
        DownloadPlan plan,
        string destinationRoot,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>
    /// Starts the worker loop. Safe to call repeatedly: the loop is a singleton,
    /// because one per plan leaves a loop running forever per download.
    /// </summary>
    /// <param name="maxConcurrentDownloads">How many transfers may run at once.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task StartAsync(int maxConcurrentDownloads, CancellationToken cancellationToken);

    /// <summary>
    /// Stops the workers and waits for in-flight transfers to finish.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task StopAsync(CancellationToken cancellationToken);

    /// <summary>Pauses everything currently running.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task PauseAllAsync(CancellationToken cancellationToken);

    /// <summary>Resumes everything currently paused.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ResumeAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Reads the current queue counters.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A snapshot of the queue.</returns>
    Task<DownloadStatistics> GetStatisticsAsync(CancellationToken cancellationToken);
}