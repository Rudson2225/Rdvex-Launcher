using RedeNerd.Domain.Instances;

namespace RedeNerd.Application.Instances;

/// <summary>
/// Abstraction for mod loader integration (Forge, Fabric, NeoForge, etc.).
/// </summary>
/// <remarks>
/// FASE 7 provides the concrete wiring behind this contract:
/// <see cref="IModLoaderCatalogue"/> resolves real upstream releases and
/// <see cref="IModLoaderInstaller"/> installs them through the download engine.
/// No loader ships as a mock — a version that does not exist upstream is
/// reported as exactly that, in plain language.
/// </remarks>
public interface IModLoaderProvider
{
    /// <summary>
    /// The loader this provider handles (e.g., "forge", "fabric", "neoforge").
    /// </summary>
    string LoaderId { get; }

    /// <summary>
    /// Whether this provider can handle the given loader ID.
    /// </summary>
    bool CanHandle(string loaderId);

    /// <summary>
    /// Prepares the loader for an instance. This may involve downloading
    /// the loader, installing it, and configuring the instance.
    /// </summary>
    /// <param name="instanceId">The target instance.</param>
    /// <param name="minecraftVersion">The Minecraft version.</param>
    /// <param name="loaderVersion">The specific loader version.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the loader was prepared successfully.</returns>
    Task<bool> PrepareLoaderAsync(
        string instanceId,
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the recommended loader version for a given Minecraft version.
    /// </summary>
    /// <param name="minecraftVersion">The Minecraft version.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The recommended loader version, or null if none is available.</returns>
    Task<string?> GetRecommendedVersionAsync(
        string minecraftVersion,
        CancellationToken cancellationToken = default);
}
