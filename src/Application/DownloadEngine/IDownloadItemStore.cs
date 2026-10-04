using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.DownloadEngine;

/// <summary>
/// The queue the manager works through: what is waiting, what is running, and what
/// already finished.
///
/// Items are addressed by <see cref="DownloadItem.Path"/>, the destination path, and
/// not by the plan they came from — the same relative path is legitimate work in two
/// different trees, so an update has to be able to ask for it again.
/// </summary>
public interface IDownloadItemStore
{
    /// <summary>
    /// Adds every item of a plan as pending work.
    /// </summary>
    /// <param name="plan">The plan whose items become queue entries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task EnqueueAsync(DownloadPlan plan, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the next pending item.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The item to work on, or null when nothing is pending.</returns>
    Task<DownloadItem?> DequeueAsync(CancellationToken cancellationToken);

    /// <summary>Marks an item as running.</summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task MarkDownloadingAsync(string path, CancellationToken cancellationToken);

    /// <summary>Marks an item as completed.</summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task MarkCompletedAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Records a failure, keeping the reason so a retry can be judged against it.
    /// </summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="errorMessage">What went wrong.</param>
    /// <param name="isRetryable">Whether trying again is worth anything.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task MarkFailedAsync(string path, string errorMessage, bool isRetryable, CancellationToken cancellationToken);

    /// <summary>Pauses an item without losing its position.</summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task PauseAsync(string path, CancellationToken cancellationToken);

    /// <summary>Resumes a paused item.</summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ResumeAsync(string path, CancellationToken cancellationToken);

    /// <summary>Cancels an item permanently.</summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task CancelAsync(string path, CancellationToken cancellationToken);

    /// <summary>Returns a failed item to the pending state.</summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RetryAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Reads one item by its destination path.
    /// </summary>
    /// <param name="path">Destination path of the item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored item, or null when the path is unknown.</returns>
    Task<DownloadItem?> GetAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the items belonging to a plan.
    /// </summary>
    /// <param name="planId">Project the plan was built for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plan's items.</returns>
    Task<IReadOnlyList<DownloadItem>> GetByPlanAsync(ModpackId planId, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the items currently in a given state.
    /// </summary>
    /// <param name="state">The state to filter on.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Every item in that state.</returns>
    Task<IReadOnlyList<DownloadItem>> GetByStateAsync(DownloadState state, CancellationToken cancellationToken);

    /// <summary>
    /// Forgets completed entries, keeping the queue from growing for the session.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ClearCompletedAsync(CancellationToken cancellationToken);
}