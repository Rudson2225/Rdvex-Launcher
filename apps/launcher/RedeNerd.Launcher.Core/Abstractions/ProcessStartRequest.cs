using System.Threading.Channels;

namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>Como iniciar um processo. Sem nenhuma API de SO na estrutura: o adapter traduz.</summary>
public sealed record ProcessStartRequest
{
    public required string ExecutablePath { get; init; }

    /// <summary>Argumentos ja separados. O Core nunca monta uma string de comando.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } =
        new Dictionary<string, string>();

    public bool RedirectStandardOutput { get; init; } = true;

    public bool RedirectStandardError { get; init; } = true;
}

/// <summary>
/// Um processo em execucao. O Core acompanha o Minecraft por aqui: stdout/stderr
/// por canal, exit code ao final, cancelamento quando o jogador desiste.
/// </summary>
public interface IProcessHandle : IDisposable
{
    long ProcessId { get; }

    bool HasExited { get; }

    int? ExitCode { get; }

    /// <summary>Linhas de saida padrao. Canais nao lancam excecao de consumidor — quem le controla o ritmo.</summary>
    ChannelReader<string> StandardOutput { get; }

    ChannelReader<string> StandardError { get; }

    Task<int> WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>Encerramento forcado (SIGTERM/kill). Nunca bloqueia a UI alem do necessario.</summary>
    Task KillAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Porta para execucao de processos.
///
/// <para>
/// <b>Dependencia:</b> o Core nao traz adapter — cada plataforma fornece o seu
/// (Windows/Linux/macOS/Android). Sem adapter registrado, o launcher falha com
/// <see cref="Domain.Errors.LauncherErrorCode.PlatformUnsupported"/> em vez de
/// fingir que iniciou o jogo.
/// </para>
/// </summary>
public interface IProcessManager
{
    Task<IProcessHandle> StartAsync(ProcessStartRequest request, CancellationToken cancellationToken);
}
