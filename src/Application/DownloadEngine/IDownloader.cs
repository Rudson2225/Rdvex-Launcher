using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.DownloadEngine;

/// <summary>
/// Fetches a single <see cref="DownloadItem"/> into a destination tree.
///
/// One item per call, not one plan: the queue that decides what runs next, how many
/// run at once and what happens when one fails lives in
/// <see cref="IDownloadManager"/>. Whatever is handed to this interface has already
/// been scheduled.
/// </summary>
public interface IDownloader
{
    /// <summary>
    /// Downloads one item, resolving mirrors and verifying the declared digests.
    /// </summary>
    /// <param name="item">The file to fetch, with its mirrors and hashes.</param>
    /// <param name="destinationRoot">Root the item's relative <see cref="DownloadItem.Path"/> resolves against.</param>
    /// <param name="progress">Optional progress sink; null when nobody is watching.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when the file arrived and verified, false otherwise.</returns>
    Task<bool> DownloadAsync(
        DownloadItem item,
        string destinationRoot,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken);
}