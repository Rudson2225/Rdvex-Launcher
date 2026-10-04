using System.Diagnostics;
using RedeNerd.Application.Instances;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// Runs a process with <see cref="System.Diagnostics.Process"/>.
///
/// This is the executor any host of <c>AddInfrastructure</c> gets. The API itself
/// never spawns a game process — the player launches Minecraft on their own
/// machine — but <see cref="ILaunchService"/> is registered for every host, and a
/// registration that cannot be constructed takes the whole container down with it
/// the moment scope validation runs (Development, and any host that asks for it).
/// The launcher can replace this with <see cref="ProcessExecutorAdapter"/> wired to
/// its own platform process manager: both registrations are <c>TryAdd</c>, so the
/// first one wins.
/// </summary>
public sealed class SystemProcessExecutor : IProcessExecutor
{
    public Task<IProcessHandle> StartAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environmentVariables,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(environmentVariables);

        // A token cancelled before the call means "do not start", not "start and
        // ignore me": once the child exists, nothing here would undo it.
        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,

            // The launcher reads the game's output elsewhere; inheriting the parent's
            // handles is what a launched game expects, and redirecting without a pump
            // is how a full pipe buffer deadlocks a child.
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // ArgumentList quotes each entry on the platforms that need it. Joining into
        // a single string would re-parse paths with spaces.
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in environmentVariables)
        {
            startInfo.Environment[key] = value;
        }

        var process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException(
                $"Failed to start process '{executablePath}': the operating system returned no process.");
        }

        return Task.FromResult<IProcessHandle>(new SystemProcessHandle(process));
    }
}

/// <summary>
/// A started child process. Owns the <see cref="System.Diagnostics.Process"/>
/// instance: disposal ends the handle, not the child.
/// </summary>
internal sealed class SystemProcessHandle : IProcessHandle
{
    private readonly Process _process;

    // Captured at start: the id stays valid after the process exits, and asking a
    // disposed Process for it does not.
    private readonly int _processId;

    public SystemProcessHandle(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        _process = process;
        _processId = process.Id;
    }

    public long ProcessId => _processId;

    public bool HasExited => _process.HasExited;

    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
    {
        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return _process.ExitCode;
    }

    public async Task KillAsync(CancellationToken cancellationToken = default)
    {
        if (_process.HasExited)
        {
            return;
        }

        try
        {
            // The whole tree, not just the child: a launcher that starts a shell or a
            // wrapper would otherwise leave the game running after a "stop".
            _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill — the outcome is what was asked for.
        }

        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _process.Dispose();
}
