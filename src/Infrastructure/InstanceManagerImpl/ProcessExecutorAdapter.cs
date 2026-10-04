using RedeNerd.Application.Instances;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// Adapts <see cref="IProcessExecutor"/> to a platform-specific process manager.
/// The launcher registers this adapter to connect the backend's launch service
/// to the platform's process execution.
/// </summary>
public sealed class ProcessExecutorAdapter : IProcessExecutor
{
    private readonly Func<string, IReadOnlyList<string>, string, IReadOnlyDictionary<string, string>, CancellationToken, Task<IProcessHandle>> _startFunc;

    public ProcessExecutorAdapter(
        Func<string, IReadOnlyList<string>, string, IReadOnlyDictionary<string, string>, CancellationToken, Task<IProcessHandle>> startFunc)
    {
        _startFunc = startFunc ?? throw new ArgumentNullException(nameof(startFunc));
    }

    public Task<IProcessHandle> StartAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environmentVariables,
        CancellationToken cancellationToken = default)
    {
        return _startFunc(executablePath, arguments, workingDirectory, environmentVariables, cancellationToken);
    }
}
