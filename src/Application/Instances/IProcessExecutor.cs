namespace RedeNerd.Application.Instances;

/// <summary>
/// Abstraction for executing a process. The Infrastructure layer adapts this
/// to platform-specific process managers (e.g., <c>IProcessManager</c> in the launcher).
/// </summary>
public interface IProcessExecutor
{
    /// <summary>
    /// Starts a process with the given executable, arguments, and working directory.
    /// </summary>
    /// <param name="executablePath">Path to the executable.</param>
    /// <param name="arguments">Command-line arguments.</param>
    /// <param name="workingDirectory">Working directory for the process.</param>
    /// <param name="environmentVariables">Environment variables to set.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle to the running process.</returns>
    Task<IProcessHandle> StartAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environmentVariables,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Handle to a running process.
/// </summary>
public interface IProcessHandle : IDisposable
{
    /// <summary>Process ID.</summary>
    long ProcessId { get; }

    /// <summary>Whether the process has exited.</summary>
    bool HasExited { get; }

    /// <summary>Exit code if the process has exited.</summary>
    int? ExitCode { get; }

    /// <summary>Waits for the process to exit.</summary>
    Task<int> WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>Kills the process.</summary>
    Task KillAsync(CancellationToken cancellationToken = default);
}
