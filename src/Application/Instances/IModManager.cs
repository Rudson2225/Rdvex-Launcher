using RedeNerd.Domain.Instances;

namespace RedeNerd.Application.Instances;

/// <summary>
/// Manages mods within an instance: list, install, remove, enable, disable.
/// </summary>
/// <remarks>
/// This service does not download mods — it delegates to the Download Engine
/// when installation requires fetching files. It does not know about
/// CurseForge or Modrinth — those are provider concerns.
/// </remarks>
public interface IModManager
{
    /// <summary>
    /// Lists all mods installed in an instance.
    /// </summary>
    /// <param name="instanceId">The instance to list mods for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of installed mods.</returns>
    Task<IReadOnlyList<ModInfo>> ListModsAsync(
        string instanceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Installs a mod into an instance.
    /// </summary>
    /// <param name="instanceId">The target instance.</param>
    /// <param name="modInfo">The mod to install.</param>
    /// <param name="downloadUrl">URL to download the mod from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The installed mod info.</returns>
    Task<ModInfo> InstallModAsync(
        string instanceId,
        ModInfo modInfo,
        string downloadUrl,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a mod from an instance.
    /// </summary>
    /// <param name="instanceId">The target instance.</param>
    /// <param name="modId">The mod ID to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the mod was removed, false if it was not found.</returns>
    Task<bool> RemoveModAsync(
        string instanceId,
        string modId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Enables a disabled mod.
    /// </summary>
    /// <param name="instanceId">The target instance.</param>
    /// <param name="modId">The mod ID to enable.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The updated mod info.</returns>
    Task<ModInfo> EnableModAsync(
        string instanceId,
        string modId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Disables an enabled mod.
    /// </summary>
    /// <param name="instanceId">The target instance.</param>
    /// <param name="modId">The mod ID to disable.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The updated mod info.</returns>
    Task<ModInfo> DisableModAsync(
        string instanceId,
        string modId,
        CancellationToken cancellationToken = default);
}
