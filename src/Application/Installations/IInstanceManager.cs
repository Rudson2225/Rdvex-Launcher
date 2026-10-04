using RedeNerd.Domain.Installations;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Installations;

/// <summary>
/// The instance lifecycle, as one surface: install, update, repair, back up, restore,
/// clone, delete.
///
/// Every method that writes takes the same lock in the implementation, because they
/// all own the same directories and the same queue entries — an update, a repair and a
/// delete landing at once would otherwise fight over the staging path and leave the
/// swap nowhere to go.
/// </summary>
public interface IInstanceManager
{
    /// <summary>
    /// Fetches a plan into a staging tree, verifies it, and commits it.
    /// </summary>
    /// <param name="plan">The plan to install from.</param>
    /// <param name="instanceName">Display name; also feeds the instance id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest of the installed instance.</returns>
    Task<InstanceManifest> InstallAsync(DownloadPlan plan, string instanceName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves an instance to another version, backing it up first.
    /// </summary>
    /// <param name="instanceId">The instance to update.</param>
    /// <param name="newVersion">The version to move to.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest of the updated instance.</returns>
    Task<InstanceManifest> UpdateAsync(string instanceId, ModpackVersion newVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-fetches the files a verification report flagged, then re-verifies.
    /// </summary>
    /// <param name="instanceId">The instance to repair.</param>
    /// <param name="report">The report saying which files need repair.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest of the repaired instance.</returns>
    Task<InstanceManifest> RepairAsync(string instanceId, InstanceVerificationReport report, CancellationToken cancellationToken = default);

    /// <summary>
    /// Snapshots an instance before an operation that could damage it.
    /// </summary>
    /// <param name="instanceId">The instance to snapshot.</param>
    /// <param name="reason">Why the backup was taken.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry describing the backup that was created.</returns>
    Task<BackupEntry> BackupAsync(string instanceId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces an instance with one of its backups.
    /// </summary>
    /// <param name="backupId">The backup to restore.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest of the restored instance.</returns>
    Task<InstanceManifest> RestoreAsync(string backupId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes an instance, moving it aside rather than erasing it outright.
    /// </summary>
    /// <param name="instanceId">The instance to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task DeleteAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies an instance under a new name and id.
    /// </summary>
    /// <param name="instanceId">The instance to clone.</param>
    /// <param name="newName">Display name for the copy.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest of the clone.</returns>
    Task<InstanceManifest> CloneAsync(string instanceId, string newName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists every installed instance.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One manifest per installed instance.</returns>
    Task<IReadOnlyList<InstanceManifest>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one instance's manifest.
    /// </summary>
    /// <param name="instanceId">The instance to read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest, or null when the instance is not installed or its manifest is unreadable.</returns>
    Task<InstanceManifest?> GetAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads an instance's lifecycle status, inferring from disk when it was never tracked.
    /// </summary>
    /// <param name="instanceId">The instance to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The current status.</returns>
    Task<InstanceStatus> GetStatusAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records an instance's lifecycle status.
    /// </summary>
    /// <param name="instanceId">The instance to update.</param>
    /// <param name="status">The status to record.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SetStatusAsync(string instanceId, InstanceStatus status, CancellationToken cancellationToken = default);
}