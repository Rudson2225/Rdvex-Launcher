using System.ComponentModel;
using RedeNerd.Application.Instances;
using RedeNerd.Infrastructure.InstanceManagerImpl;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

/// <summary>
/// The executor behind <see cref="LaunchService"/>. Real child processes, not
/// mocks: a launch depends on the exit code, the working directory, the
/// environment the game inherits and a stop that really ends the process, and
/// none of that survives being faked.
/// </summary>
public sealed class SystemProcessExecutorTests
{
    private static readonly TimeSpan WaitBudget = TimeSpan.FromSeconds(20);

    private readonly SystemProcessExecutor _executor = new();

    [Fact]
    public async Task StartAsync_reports_the_exit_code_of_the_child()
    {
        var ct = TestContext.Current.CancellationToken;
        var (executable, arguments) = ExitCommand(exitCode: 7);

        using IProcessHandle handle = await _executor.StartAsync(
            executable, arguments, Directory.GetCurrentDirectory(), EmptyEnvironment(), ct);

        Assert.True(handle.ProcessId > 0);

        using var wait = new CancellationTokenSource(WaitBudget);
        var exitCode = await handle.WaitForExitAsync(wait.Token);

        Assert.Equal(7, exitCode);
        Assert.True(handle.HasExited);
        Assert.Equal(7, handle.ExitCode);
    }

    [Fact]
    public async Task StartAsync_runs_in_the_working_directory_and_passes_the_environment()
    {
        var ct = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("rn-executor-");

        try
        {
            var (executable, arguments) = ProbeCommand();
            using IProcessHandle handle = await _executor.StartAsync(
                executable,
                arguments,
                directory.FullName,
                new Dictionary<string, string> { ["AUDIT_VALUE"] = "inherited" },
                ct);

            using var wait = new CancellationTokenSource(WaitBudget);
            await handle.WaitForExitAsync(wait.Token);

            // The probe is only readable at the path we asked for if the child
            // actually started in the directory we handed it, and its content is
            // only there if the environment travelled with it.
            var probe = await File.ReadAllTextAsync(Path.Combine(directory.FullName, "probe.txt"), ct);

            Assert.Contains("inherited", probe, StringComparison.Ordinal);
            Assert.Equal(directory.FullName, ProbeWorkingDirectory(probe));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task KillAsync_ends_the_process_and_is_safe_to_repeat()
    {
        var ct = TestContext.Current.CancellationToken;
        var (executable, arguments) = LongRunningCommand();

        using IProcessHandle handle = await _executor.StartAsync(
            executable, arguments, Directory.GetCurrentDirectory(), EmptyEnvironment(), ct);

        using var wait = new CancellationTokenSource(WaitBudget);
        await handle.KillAsync(wait.Token);

        Assert.True(handle.HasExited);

        var exitCode = await handle.WaitForExitAsync(wait.Token);
        Assert.NotEqual(0, exitCode);

        // The second stop is what a user pressing "stop" twice produces.
        await handle.KillAsync(wait.Token);
        Assert.True(handle.HasExited);
    }

    [Fact]
    public async Task StartAsync_rejects_a_cancelled_token_without_starting_anything()
    {
        var (executable, arguments) = ExitCommand(exitCode: 0);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _executor.StartAsync(
            executable,
            arguments,
            Directory.GetCurrentDirectory(),
            EmptyEnvironment(),
            cancellation.Token));
    }

    [Fact]
    public async Task StartAsync_surfaces_a_missing_executable()
    {
        var ct = TestContext.Current.CancellationToken;

        // Not wrapped into a friendlier exception: what failed is that the binary
        // does not exist, and the native reason is the useful part of the message.
        await Assert.ThrowsAsync<Win32Exception>(() => _executor.StartAsync(
            Path.Combine(Path.GetTempPath(), "rn-executor-does-not-exist"),
            ["--version"],
            Directory.GetCurrentDirectory(),
            EmptyEnvironment(),
            ct));
    }

    private static Dictionary<string, string> EmptyEnvironment() => [];

    private static (string Executable, string[] Arguments) ExitCommand(int exitCode) =>
        OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/c", $"exit {exitCode}"])
            : ("/bin/sh", ["-c", $"exit {exitCode}"]);

    private static (string Executable, string[] Arguments) ProbeCommand() =>
        OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/c", "cd > probe.txt && echo %AUDIT_VALUE% >> probe.txt"])
            : ("/bin/sh", ["-c", "pwd > probe.txt && printf %s \"$AUDIT_VALUE\" >> probe.txt"]);

    private static (string Executable, string[] Arguments) LongRunningCommand() =>
        OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/c", "ping -n 30 127.0.0.1 > nul"])
            : ("/bin/sh", ["-c", "sleep 30"]);

    private static string ProbeWorkingDirectory(string probe) =>
        probe[..probe.IndexOfAny(['\r', '\n'])];
}
