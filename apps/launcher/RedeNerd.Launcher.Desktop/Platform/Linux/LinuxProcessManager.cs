using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Desktop.Platform.Linux;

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

        if (request.RedirectStandardOutput)
        {
            // The pump lives as long as the child process, not as long as the request that
            // started it: cancelling the caller must not stop reading the output.
            _ = Task.Run(async () =>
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
            _ = Task.Run(async () =>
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

        var handle = new LinuxProcessHandle(process, stdoutChannel, stderrChannel);
        return await Task.FromResult<IProcessHandle>(handle);
    }

    private sealed class LinuxProcessHandle : IProcessHandle
    {
        private readonly Process _process;
        private readonly ChannelReader<string> _stdout;
        private readonly ChannelReader<string> _stderr;

        public LinuxProcessHandle(Process process, ChannelReader<string> stdout, ChannelReader<string> stderr)
        {
            _process = process;
            _stdout = stdout;
            _stderr = stderr;
        }

        public long ProcessId => _process.Id;

        public bool HasExited => _process.HasExited;

        public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

        public ChannelReader<string> StandardOutput => _stdout;

        public ChannelReader<string> StandardError => _stderr;

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<int>();
            // The continuation has to run even when the caller walks away, or nobody would
            // ever complete the task the caller is awaiting.
            _process.WaitForExitAsync(cancellationToken).ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    tcs.SetException(t.Exception!);
                }
                else if (t.IsCanceled)
                {
                    tcs.SetCanceled();
                }
                else
                {
                    tcs.SetResult(_process.ExitCode);
                }
            }, CancellationToken.None);
            return tcs.Task;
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
            _process.Dispose();
        }
    }
}
