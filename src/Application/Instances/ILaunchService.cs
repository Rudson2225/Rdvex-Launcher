using RedeNerd.Domain.Instances;

namespace RedeNerd.Application.Instances;

/// <summary>
/// Orchestrates launching a Minecraft instance. Validates the instance,
/// resolves Java, assembles the classpath, and starts the game process.
/// </summary>
/// <remarks>
/// This service does not implement process execution — it delegates to
/// <c>IProcessManager</c> (launcher) or an equivalent adapter. It also does
/// not implement Java detection — it consumes <c>IJavaManager</c>.
/// </remarks>
public interface ILaunchService
{
    /// <summary>
    /// Launches an instance with the given context.
    /// </summary>
    /// <param name="context">Launch configuration (Java path, memory, etc.).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Launch result with process ID or error details.</returns>
    Task<InstanceLaunchResult> LaunchAsync(
        InstanceLaunchContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a running instance.
    /// </summary>
    /// <param name="instanceId">The instance to stop.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the instance was stopped, false if it was not running.</returns>
    Task<bool> StopAsync(
        string instanceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the current status of an instance.
    /// </summary>
    /// <param name="instanceId">The instance to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The current lifecycle status.</returns>
    Task<InstanceStatus> GetStatusAsync(
        string instanceId,
        CancellationToken cancellationToken = default);
}
