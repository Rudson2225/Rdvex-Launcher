using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Errors;

namespace Rdvex.Launcher.Desktop.Platform;

/// <summary>
/// Base dos adapters de processo do desktop. Implementa o ciclo de vida comum a
/// Windows/Linux/macOS: pumps de stdout/stderr que vivem enquanto o filho,
/// Dispose que nunca mata, KillAsync explícito e readoção de PID.
///
/// <para>
/// Cada SO só diz o que aceita como executável e, no Linux, como isolar a sessão.
/// O Core continua sem conhecer API de SO.
/// </para>
/// </summary>
public abstract class ProcessManagerBase : IProcessManager
{
    /// <summary>Nome mostrado na mensagem de erro quando o executável não é Java.</summary>
    protected abstract string ExpectedExecutable { get; }

    protected abstract bool IsExpectedExecutable(string executablePath);

    /// <summary>
    /// Comando que isola a sessão do filho (setsid no Linux). Quando presente, o
    /// executável Java vira o primeiro argumento do wrapper. Nulo = iniciar direto.
    /// </summary>
    protected virtual string? ResolveSessionWrapper() => null;

    /// <summary>
    /// Última chance de reescrever os argumentos antes do <see cref="Process.Start"/>
    /// (o Windows troca um classpath grande por um argument file). A base não
    /// reescreve nada; <paramref name="cleanupFile"/> é o arquivo temporário que o
    /// handle apaga quando o filho terminar.
    /// </summary>
    protected virtual IReadOnlyList<string> PrepareArguments(
        IReadOnlyList<string> arguments,
        out string? cleanupFile)
    {
        cleanupFile = null;
        return arguments;
    }

    public async Task<IProcessHandle> StartAsync(ProcessStartRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(request.ExecutablePath) ||
            !IsExpectedExecutable(request.ExecutablePath))
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                $"ProcessManager espera executável '{ExpectedExecutable}'.",
                new Dictionary<string, string> { ["fileName"] = request.ExecutablePath ?? "null" });
        }

        cancellationToken.ThrowIfCancellationRequested();

        var executablePath = request.ExecutablePath;
        var arguments = new List<string>(request.Arguments.Count + 1);

        // setsid executa o java no mesmo PID (só faz fork se já for líder de
        // grupo, o que não é o caso de um filho recém-criado). O PID gravado no
        // lock continua sendo o da JVM.
        if (ResolveSessionWrapper() is { } wrapper)
        {
            executablePath = wrapper;
            arguments.Add(request.ExecutablePath);
        }

        arguments.AddRange(request.Arguments);
        var preparedArguments = PrepareArguments(arguments, out var argumentsFile);

        Process? process;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = request.WorkingDirectory,
                RedirectStandardOutput = request.RedirectStandardOutput,
                RedirectStandardError = request.RedirectStandardError,
                RedirectStandardInput = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // ArgumentList cita cada argumento; juntar em uma string re-quebra
            // caminhos com espaço (inclusive o do executável quando há setsid).
            foreach (var argument in preparedArguments)
            {
                psi.ArgumentList.Add(argument);
            }

            foreach (var env in request.EnvironmentVariables)
            {
                psi.EnvironmentVariables[env.Key] = env.Value;
            }

            process = Process.Start(psi);
        }
        catch
        {
            ArgFileWriter.Cleanup(argumentsFile);
            throw;
        }

        if (process == null)
        {
            ArgFileWriter.Cleanup(argumentsFile);
            throw new LauncherException(
                LauncherErrorCode.ProcessError,
                "Falha ao iniciar processo Java.",
                new Dictionary<string, string> { ["command"] = $"{executablePath} {string.Join(" ", preparedArguments)}" });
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

        var handle = new ManagedProcessHandle(process, stdoutChannel, stderrChannel, stdoutPump, stderrPump, argumentsFile);
        return await Task.FromResult<IProcessHandle>(handle);
    }

    /// <summary>
    /// Readota um PID que já existe (JVM de um launcher anterior). Como o launcher
    /// não é o pai, stdout/stderr não são recuperáveis: os canais vêm completos e
    /// vazios. Existência, nome e início continuam legíveis pelo <see cref="Process"/>.
    /// </summary>
    public Task<IProcessHandle?> TryAttachAsync(int processId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (processId <= 0)
        {
            return Task.FromResult<IProcessHandle?>(null);
        }

        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                process.Dispose();
                return Task.FromResult<IProcessHandle?>(null);
            }

            var stdoutChannel = Channel.CreateUnbounded<string>();
            stdoutChannel.Writer.Complete();
            var stderrChannel = Channel.CreateUnbounded<string>();
            stderrChannel.Writer.Complete();

            var handle = new ManagedProcessHandle(
                process,
                stdoutChannel.Reader,
                stderrChannel.Reader,
                Task.CompletedTask,
                Task.CompletedTask,
                argumentsFile: null);

            return Task.FromResult<IProcessHandle?>(handle);
        }
        catch (ArgumentException)
        {
            process?.Dispose();
            return Task.FromResult<IProcessHandle?>(null);
        }
        catch (InvalidOperationException)
        {
            process?.Dispose();
            return Task.FromResult<IProcessHandle?>(null);
        }
    }

    private sealed class ManagedProcessHandle : IProcessHandle
    {
        private readonly Process _process;
        private readonly ChannelReader<string> _stdout;
        private readonly ChannelReader<string> _stderr;
        private readonly Task _stdoutPump;
        private readonly Task _stderrPump;
        private readonly string? _argumentsFile;

        public ManagedProcessHandle(
            Process process,
            ChannelReader<string> stdout,
            ChannelReader<string> stderr,
            Task stdoutPump,
            Task stderrPump,
            string? argumentsFile)
        {
            _process = process;
            _stdout = stdout;
            _stderr = stderr;
            _stdoutPump = stdoutPump;
            _stderrPump = stderrPump;
            _argumentsFile = argumentsFile;

            if (argumentsFile is not null)
            {
                // O Java lê o argfile no boot, mas apagar antes de o processo sair
                // pode correr com a leitura. A limpeza espera a saída real.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await process.WaitForExitAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Handle descartado/kill sem espera: a limpeza vale mesmo assim.
                    }
                    finally
                    {
                        ArgFileWriter.Cleanup(argumentsFile);
                    }
                }, CancellationToken.None);
            }
        }

        public long ProcessId => _process.Id;

        public bool HasExited => SafeHasExited();

        public int? ExitCode
        {
            get
            {
                try
                {
                    return _process.HasExited ? _process.ExitCode : null;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        public string? ProcessName
        {
            get
            {
                try
                {
                    return _process.ProcessName;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
                catch (Win32Exception)
                {
                    return null;
                }
            }
        }

        public DateTimeOffset? StartTimeUtc
        {
            get
            {
                try
                {
                    return new DateTimeOffset(_process.StartTime.ToUniversalTime(), TimeSpan.Zero);
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
                catch (Win32Exception)
                {
                    return null;
                }
            }
        }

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
            if (SafeHasExited())
            {
                return;
            }

            try
            {
                // Explicit stop kills the tree (wrapper/setsid children included);
                // this is the opposite of Dispose, which never kills.
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Exited between the check and the kill — the outcome is what was asked for.
                return;
            }
            catch (Win32Exception)
            {
                return;
            }

            await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            ArgFileWriter.Cleanup(_argumentsFile);
        }

        public void Dispose()
        {
            if (!SafeHasExited())
            {
                // DETACH DELIBERADO: fechar o launcher não pode matar o jogo.
                // Também não descartamos o Process: ele é dono dos pipes de
                // stdout/stderr, e fechar a ponta de leitura pode entregar
                // SIGPIPE ao filho na próxima escrita. O SO fecha tudo quando o
                // processo do launcher terminar; se o filho sair antes, o
                // observador de saída chama Dispose de novo e aí sim libera.
                return;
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
            ArgFileWriter.Cleanup(_argumentsFile);
        }

        private bool SafeHasExited()
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                // Inclui ObjectDisposedException: o handle já foi liberado.
                return true;
            }
        }
    }
}
