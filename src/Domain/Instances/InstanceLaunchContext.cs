namespace RedeNerd.Domain.Instances;

/// <summary>
/// Everything needed to launch an instance: Java path, memory, game directory.
/// Passed from the launcher to <c>ILaunchService</c>.
/// </summary>
public sealed record InstanceLaunchContext
{
    /// <summary>The instance to launch.</summary>
    public required string InstanceId { get; init; }

    /// <summary>Path to the Java executable (java or javaw).</summary>
    public required string JavaExecutablePath { get; init; }

    /// <summary>Minimum memory in MB (-Xms).</summary>
    public int MinimumMemoryMB { get; init; } = 512;

    /// <summary>Maximum memory in MB (-Xmx).</summary>
    public int MaximumMemoryMB { get; init; } = 4096;

    /// <summary>Absolute path to the instance directory.</summary>
    public required string InstanceDirectory { get; init; }

    /// <summary>Working directory for the process. Usually the same as InstanceDirectory.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Additional JVM arguments (e.g., -XX:+UseG1GC).</summary>
    public IReadOnlyList<string> ExtraJvmArguments { get; init; } = [];

    /// <summary>Additional game arguments (e.g., --fullscreen).</summary>
    public IReadOnlyList<string> ExtraGameArguments { get; init; } = [];

    /// <summary>Environment variables to set for the process.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } =
        new Dictionary<string, string>();

    /// <summary>Validates the context. Throws <see cref="ArgumentException"/> for invalid values.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(InstanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(JavaExecutablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(InstanceDirectory);

        if (MinimumMemoryMB < 256)
        {
            throw new ArgumentException(
                $"MinimumMemoryMB must be at least 256, got {MinimumMemoryMB}.",
                nameof(MinimumMemoryMB));
        }

        if (MaximumMemoryMB < 512)
        {
            throw new ArgumentException(
                $"MaximumMemoryMB must be at least 512, got {MaximumMemoryMB}.",
                nameof(MaximumMemoryMB));
        }

        if (MinimumMemoryMB > MaximumMemoryMB)
        {
            throw new ArgumentException(
                $"MinimumMemoryMB ({MinimumMemoryMB}) cannot exceed MaximumMemoryMB ({MaximumMemoryMB}).",
                nameof(MinimumMemoryMB));
        }
    }
}

/// <summary>
/// Result of a launch attempt. Contains the process handle on success,
/// or an error message on failure.
/// </summary>
public sealed record InstanceLaunchResult
{
    /// <summary>True if the launch was successful.</summary>
    public bool Success { get; init; }

    /// <summary>Process ID when the game is running.</summary>
    public long? ProcessId { get; init; }

    /// <summary>Error message when launch fails.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Error code for programmatic handling.</summary>
    public LaunchErrorCode? ErrorCode { get; init; }

    public static InstanceLaunchResult Ok(long processId) => new()
    {
        Success = true,
        ProcessId = processId,
    };

    public static InstanceLaunchResult Fail(LaunchErrorCode code, string message) => new()
    {
        Success = false,
        ErrorCode = code,
        ErrorMessage = message,
    };
}

/// <summary>
/// Error codes for launch failures.
/// </summary>
public enum LaunchErrorCode
{
    /// <summary>Instance not found or manifest unreadable.</summary>
    InstanceNotFound = 0,

    /// <summary>Java runtime not found or incompatible.</summary>
    JavaNotFound = 1,

    /// <summary>Required files are missing.</summary>
    FilesMissing = 2,

    /// <summary>Process failed to start.</summary>
    ProcessStartFailed = 3,

    /// <summary>Process exited immediately with an error.</summary>
    ProcessExited = 4,

    /// <summary>Instance is already running.</summary>
    AlreadyRunning = 5,

    /// <summary>Instance is not in a launchable state.</summary>
    InvalidState = 6,
}
