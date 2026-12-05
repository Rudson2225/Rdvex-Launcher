using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Errors;

namespace Rdvex.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="IProcessManager"/>.
/// Inicia o processo do Minecraft via java com classpath, natives e argumentos corretos.
/// </summary>
public sealed class LinuxProcessManager : IProcessManager
{
    public async Task<IProcessHandle> StartAsync(ProcessStartRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(request.ExecutablePath) ||
            !request.ExecutablePath.EndsWith("java", StringComparison.OrdinalIgnoreCase))
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                "ProcessManager espera executável 'java'.",
                new Dictionary<string, string> { ["fileName"] = request.ExecutablePath ?? "null" });
        }

        var psi = new ProcessStartInfo
        {
            FileName = request.ExecutablePath,
            Arguments = string.Join(" ", request.Arguments),
            WorkingDirectory = request.WorkingDirectory,
            RedirectStandardOutput = request.RedirectStandardOutput,
            RedirectStandardError = request.RedirectStandardError,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var env in request.EnvironmentVariables)
        {
            psi.EnvironmentVariables[env.Key] = env.Value;
        }

        var process = Process.Start(psi);
        if (process == null)
        {
            throw new LauncherException(
                LauncherErrorCode.ProcessError,
                "Falha ao iniciar processo Java.",
                new Dictionary<string, string> { ["command"] = $"{psi.FileName} {psi.Arguments}" });
        }

        var stdoutChannel = Channel.CreateUnbounded<string>();
        var stderrChannel = Channel.CreateUnbounded<string>();
        var stdoutPump = Task.CompletedTask;
        var stderrPump = Task.CompletedTask;

        if (request.RedirectStandardOutput)
        {
            // The pump lives as long as the child process, not as long as the request that
            // started it: cancelling the caller must not stop reading the output.
            stdoutPump = Task.Run(async () =>
            {
                try
                {
                    string? line;
                    while ((line = await process.StandardOutput.ReadLineAsync()) != null)
                    {
                        await stdoutChannel.Writer.WriteAsync(line);
                    }
                }
                finally
                {
                    stdoutChannel.Writer.Complete();
                }
            }, CancellationToken.None);
        }
        else
        {
            stdoutChannel.Writer.Complete();
        }

        if (request.RedirectStandardError)
        {
            stderrPump = Task.Run(async () =>
            {
                try
                {
                    string? line;
                    while ((line = await process.StandardError.ReadLineAsync()) != null)
                    {
                        await stderrChannel.Writer.WriteAsync(line);
                    }
                }
                finally
                {
                    stderrChannel.Writer.Complete();
                }
            }, CancellationToken.None);
        }
        else
        {
            stderrChannel.Writer.Complete();
        }

        var handle = new LinuxProcessHandle(process, stdoutChannel, stderrChannel, stdoutPump, stderrPump);
        return await Task.FromResult<IProcessHandle>(handle);
    }

    private sealed class LinuxProcessHandle : IProcessHandle
    {
        private readonly Process _process;
        private readonly ChannelReader<string> _stdout;
        private readonly ChannelReader<string> _stderr;
        private readonly Task _stdoutPump;
        private readonly Task _stderrPump;

        public LinuxProcessHandle(
            Process process,
            ChannelReader<string> stdout,
            ChannelReader<string> stderr,
            Task stdoutPump,
            Task stderrPump)
        {
            _process = process;
            _stdout = stdout;
            _stderr = stderr;
            _stdoutPump = stdoutPump;
            _stderrPump = stderrPump;
        }

        public long ProcessId => _process.Id;

        public bool HasExited => _process.HasExited;

        public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

        public ChannelReader<string> StandardOutput => _stdout;

        public ChannelReader<string> StandardError => _stderr;

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            // The OS process is gone, but bytes may still be buffered in the pipes. Wait for
            // both pumps before reporting the exit code; otherwise a caller that stops reading
            // as soon as WaitForExitAsync returns can lose the tail of the output.
            try
            {
                await Task.WhenAll(_stdoutPump, _stderrPump).ConfigureAwait(false);
            }
            catch
            {
                // A pump failure (broken pipe, stream disposed during shutdown) must not mask
                // the real exit code; each pump still completes its channel in the finally.
            }

            return _process.ExitCode;
        }

        public async Task KillAsync(CancellationToken cancellationToken)
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                await _process.WaitForExitAsync(cancellationToken);
            }
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                try { _process.Kill(); } catch { }
            }

            // Killing the process closes the pipes, so the pumps reach EOF and complete their
            // channels. Give them a bounded chance to finish before the streams are disposed;
            // otherwise they fault against a disposed stream with nobody observing it.
            try
            {
                Task.WaitAll([_stdoutPump, _stderrPump], TimeSpan.FromSeconds(5));
            }
            catch
            {
                // Dispose is best-effort cleanup: never throw because output could not be drained.
            }

            _process.Dispose();
        }
    }
}
