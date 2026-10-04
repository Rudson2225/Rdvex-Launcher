namespace RedeNerd.Domain.Instances;

/// <summary>
/// Lifecycle status of an instance. Distinct from <see cref="InstanceState"/>,
/// which describes health (healthy, needs-repair, etc.). This enum tracks
/// what the instance is *doing* right now.
/// </summary>
public enum InstanceStatus
{
    /// <summary>Instance record exists but no files have been installed yet.</summary>
    Created = 0,

    /// <summary>Files are being downloaded and installed.</summary>
    Installing = 1,

    /// <summary>Instance is fully installed and ready to launch.</summary>
    Ready = 2,

    /// <summary>An update is in progress.</summary>
    Updating = 3,

    /// <summary>A repair operation is in progress.</summary>
    Repairing = 4,

    /// <summary>The launch process is being prepared.</summary>
    Launching = 5,

    /// <summary>The game process is running.</summary>
    Running = 6,

    /// <summary>The game process is being stopped.</summary>
    Stopping = 7,

    /// <summary>The game process has stopped.</summary>
    Stopped = 8,

    /// <summary>The instance is in an error state.</summary>
    Error = 9,
}

/// <summary>
/// Defines valid state transitions. Invalid transitions throw
/// <see cref="InvalidOperationException"/> in the status tracker.
/// </summary>
public static class InstanceStatusTransitions
{
    /// <summary>
    /// Returns true when transitioning from <paramref name="from"/> to
    /// <paramref name="to"/> is a valid lifecycle move.
    /// </summary>
    public static bool IsValid(InstanceStatus from, InstanceStatus to) => (from, to) switch
    {
        (InstanceStatus.Created, InstanceStatus.Installing) => true,
        (InstanceStatus.Created, InstanceStatus.Error) => true,

        (InstanceStatus.Installing, InstanceStatus.Ready) => true,
        (InstanceStatus.Installing, InstanceStatus.Error) => true,

        (InstanceStatus.Ready, InstanceStatus.Updating) => true,
        (InstanceStatus.Ready, InstanceStatus.Repairing) => true,
        (InstanceStatus.Ready, InstanceStatus.Launching) => true,
        (InstanceStatus.Ready, InstanceStatus.Error) => true,

        (InstanceStatus.Updating, InstanceStatus.Ready) => true,
        (InstanceStatus.Updating, InstanceStatus.Error) => true,

        (InstanceStatus.Repairing, InstanceStatus.Ready) => true,
        (InstanceStatus.Repairing, InstanceStatus.Error) => true,

        (InstanceStatus.Launching, InstanceStatus.Running) => true,
        (InstanceStatus.Launching, InstanceStatus.Error) => true,

        (InstanceStatus.Running, InstanceStatus.Stopping) => true,
        (InstanceStatus.Running, InstanceStatus.Error) => true,

        (InstanceStatus.Stopping, InstanceStatus.Stopped) => true,
        (InstanceStatus.Stopping, InstanceStatus.Error) => true,

        (InstanceStatus.Stopped, InstanceStatus.Launching) => true,
        (InstanceStatus.Stopped, InstanceStatus.Updating) => true,
        (InstanceStatus.Stopped, InstanceStatus.Repairing) => true,

        (InstanceStatus.Error, InstanceStatus.Installing) => true,
        (InstanceStatus.Error, InstanceStatus.Repairing) => true,
        (InstanceStatus.Error, InstanceStatus.Created) => true,

        _ => false,
    };
}
