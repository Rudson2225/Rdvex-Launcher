using RedeNerd.Domain.Installations;

namespace RedeNerd.Application.Installations;

/// <summary>
/// Takes and returns point-in-time copies of an instance's saves and configuration.
///
/// Backups are what make an update safe to attempt: the manager takes one before it
/// touches anything, so a failed update has a tree to go back to. That is also why the
/// interface is addressed by backup id on restore — the caller restoring is holding an
/// id from a list, not a path it computed.
/// </summary>
public interface IBackupService
{
    /// <summary>
    /// Copies an instance's saves and configuration into a new backup.
    /// </summary>
    /// <param name="instanceId">The instance to snapshot.</param>
    /// <param name="reason">Why the backup was taken, recorded on the entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry describing the backup that was created.</returns>
    Task<BackupEntry> CreateBackupAsync(string instanceId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts an instance back the way a backup found it.
    /// </summary>
    /// <param name="backupId">The backup to restore.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The manifest of the restored instance.</returns>
    Task<InstanceManifest> RestoreAsync(string backupId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the backups held for an instance, newest first.
    /// </summary>
    /// <param name="instanceId">The instance whose backups to list.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Every backup recorded for the instance.</returns>
    Task<IReadOnlyList<BackupEntry>> ListBackupsAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a backup. Deleting one that is already gone is not an error.
    /// </summary>
    /// <param name="backupId">The backup to delete.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task DeleteBackupAsync(string backupId, CancellationToken cancellationToken = default);
}