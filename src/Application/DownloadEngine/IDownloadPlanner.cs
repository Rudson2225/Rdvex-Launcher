using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.DownloadEngine;

/// <summary>
/// Turns a provider's <see cref="ModpackVersion"/> into the concrete file list that
/// gets downloaded.
///
/// Planning is separate from fetching because the two fail differently and are
/// retried differently: a plan that cannot be built is a provider or compatibility
/// problem the user has to hear about, while a download that fails is transient.
/// </summary>
public interface IDownloadPlanner
{
    /// <summary>
    /// Builds the download plan for a modpack version.
    /// </summary>
    /// <param name="version">The version whose files should be fetched.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plan, carrying the items and any diagnostics gathered on the way.</returns>
    Task<DownloadPlan> CreatePlanAsync(ModpackVersion version, CancellationToken cancellationToken);
}