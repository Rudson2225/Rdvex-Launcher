using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Desktop.Platform.Linux;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// Regressao do deadlock de pipe buffer: o processo escreve mais que os 64 KiB do
/// buffer do SO e <see cref="LinuxProcessManager"/> precisa drenar stdout/stderr por
/// completo antes de <c>WaitForExitAsync</c> devolver o exit code.
/// </summary>
public class LinuxProcessManagerTests
{
    private const int ExpectedLines = 20000;

    [Fact]
    public async Task WaitForExitAsync_drena_stdout_maior_que_pipe_buffer_sem_deadlock()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), $"rdvex-proc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var executable = Path.Combine(root, "java");

        try
        {
            // O manager exige um executavel terminado em "java"; o script shebang atende
            // ao contrato sem depender de uma JVM real. ~20000 linhas passam de 64 KiB.
            await File.WriteAllTextAsync(
                executable,
                "#!/usr/bin/env bash\n" +
                $"for i in $(seq 1 {ExpectedLines}); do echo \"linha $i\"; done\n",
                TestContext.Current.CancellationToken);
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var manager = new LinuxProcessManager();
            using var handle = await manager.StartAsync(
                new ProcessStartRequest
                {
                    ExecutablePath = executable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
                TestContext.Current.CancellationToken);

            var lines = new List<string>(ExpectedLines);
            var consumer = Task.Run(async () =>
            {
                await foreach (var line in handle.StandardOutput.ReadAllAsync(TestContext.Current.CancellationToken))
                {
                    lines.Add(line);
                }
            }, TestContext.Current.CancellationToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            var exitCode = await handle.WaitForExitAsync(timeout.Token);

            Assert.Equal(0, exitCode);

            // Completion de Channel.Unbounded so completa depois que o consumidor
            // drena tudo; drenar primeiro evita a corrida entre o assert e o consumer.
            await consumer.WaitAsync(timeout.Token);

            Assert.True(
                handle.StandardOutput.Completion.IsCompleted,
                "WaitForExitAsync retornou antes de o pump de stdout concluir o canal");
            Assert.True(
                handle.StandardError.Completion.IsCompleted,
                "WaitForExitAsync retornou antes de o pump de stderr concluir o canal");

            Assert.Equal(ExpectedLines, lines.Count);
            Assert.Equal("linha 1", lines[0]);
            Assert.Equal($"linha {ExpectedLines}", lines[^1]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
