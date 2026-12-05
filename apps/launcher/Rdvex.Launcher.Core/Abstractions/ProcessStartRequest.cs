using System.Threading.Channels;

namespace Rdvex.Launcher.Core.Abstractions;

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
///
/// <para>
/// <b>Ciclo de vida:</b> <see cref="IDisposable.Dispose"/> solta o handle do
/// processo, nunca encerra o filho. Encerrar e uma acao explicita de
/// <see cref="KillAsync"/>; um launcher que fecha (ou crasha) nao pode derrubar
/// o jogo junto. O adapter que implementa esta interface mantem os pipes e o
/// objeto de processo vivos enquanto o filho roda, porque fechar a ponta de
/// leitura pode matar o filho com SIGPIPE na proxima escrita.
/// </para>
/// </summary>
public interface IProcessHandle : IDisposable
{
    long ProcessId { get; }

    bool HasExited { get; }

    int? ExitCode { get; }

    /// <summary>Linhas de saida padrao. Canais nao lancam excecao de consumidor — quem le controla o ritmo.</summary>
    ChannelReader<string> StandardOutput { get; }

    ChannelReader<string> StandardError { get; }

    /// <summary>
    /// Nome do executavel quando o adapter consegue ler sem privilegio; usado
    /// apenas como pista no diagnostico de PID reciclado. Nulo quando indisponivel.
    /// </summary>
    string? ProcessName => null;

    /// <summary>
    /// Inicio do processo em UTC, quando o adapter consegue ler. E a defesa mais
    /// forte contra PID reciclado: um processo que comecou depois do lock nao e
    /// o que o lock descreve. Nulo quando indisponivel.
    /// </summary>
    DateTimeOffset? StartTimeUtc => null;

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

    /// <summary>
    /// Anexa a um processo que ja esta rodando (o Java de um launcher anterior),
    /// sem inicia-lo de novo. Nulo quando o PID nao existe mais.
    ///
    /// <para>
    /// A implementacao padrao lanca <see cref="NotSupportedException"/> para nao
    /// quebrar adapters que so sabem iniciar processos: a reconciliacao registra
    /// <see cref="Rdvex.Launcher.Core.Application.Instances.InstanceReconciliationState.Unknown"/> e
    /// <b>preserva</b> o lock, em vez de apagar o lock de uma JVM viva por nao
    /// conseguir inspeciona-la. O adapter real (Linux/Windows) deve implementar.
    /// </para>
    /// </summary>
    Task<IProcessHandle?> TryAttachAsync(int processId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Este adapter de processos nao sabe readotar um PID existente.");
}
