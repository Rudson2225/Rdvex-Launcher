using System.Collections.ObjectModel;

namespace RedeNerd.Launcher.Core.Domain.Errors;

/// <summary>
/// Excecao tipada do Core.
///
/// <para>
/// Regra: nenhum fluxo do launcher devolve "algo deu errado" como unica pista.
/// Todo erro que cruza a fronteira de um servico carrega <see cref="Code"/>,
/// <see cref="Retryable"/> e um contexto estruturado (caminho, url, instancia)
/// que o diagnostico pode mostrar sem vazar segredo.
/// </para>
/// </summary>
public sealed class LauncherException : Exception
{
    public LauncherErrorCode Code { get; }

    public bool Retryable { get; }

    /// <summary>Contexto estruturado. Nunca deve conter senha, token ou cookie.</summary>
    public IReadOnlyDictionary<string, string> Context { get; }

    /// <summary>Mensagem curta em linguagem de jogador, pronta para a UI.</summary>
    public string UserMessage => LauncherErrorCodes.ToUserMessage(Code);

    public LauncherException(LauncherErrorCode code, string message)
        : base(message)
    {
        Code = code;
        Retryable = LauncherErrorCodes.IsRetryable(code);
        Context = new Dictionary<string, string>();
    }

    public LauncherException(LauncherErrorCode code, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = code;
        Retryable = LauncherErrorCodes.IsRetryable(code);
        Context = new Dictionary<string, string>();
    }

    public LauncherException(
        LauncherErrorCode code,
        string message,
        IReadOnlyDictionary<string, string>? context,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Retryable = LauncherErrorCodes.IsRetryable(code);
        Context = context is null
            ? new Dictionary<string, string>()
            : new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(context));
    }

    /// <summary>Construtor canonico de uma excecao. Mantido para satisfazer a regra de design CA1032.</summary>
    public LauncherException()
        : this(LauncherErrorCode.Unknown, "Erro inesperado no launcher.")
    {
    }

    public LauncherException(string message)
        : this(LauncherErrorCode.Unknown, message)
    {
    }

    public LauncherException(string message, Exception innerException)
        : this(LauncherErrorCode.Unknown, message, innerException)
    {
    }

    public static LauncherException Cancelled(string operation, IReadOnlyDictionary<string, string>? context = null) =>
        new(LauncherErrorCode.Cancelled, $"{operation} foi cancelada.", context);

    public static LauncherException Wrap(
        LauncherErrorCode code,
        string message,
        Exception innerException,
        IReadOnlyDictionary<string, string>? context = null) =>
        innerException is LauncherException already && already.Code == code
            ? already
            : new LauncherException(code, message, context, innerException);

    /// <summary>
    /// Mapeia as excecoes do BCL para codigos do launcher. Aqui e onde
    /// "System.Net.Http.HttpRequestException" vira algo que a UI sabe exibir —
    /// e o unico lugar do Core onde esse mapeamento mora.
    /// </summary>
    public static LauncherException From(Exception exception, string operation) => exception switch
    {
        LauncherException typed => typed,
        TaskCanceledException => new LauncherException(
            LauncherErrorCode.Timeout,
            $"{operation}: tempo esgotado.",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
        OperationCanceledException => Cancelled(operation),
        UnauthorizedAccessException => new LauncherException(
            LauncherErrorCode.PermissionDenied,
            $"{operation}: sem permissao de acesso ao arquivo.",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
        DirectoryNotFoundException => new LauncherException(
            LauncherErrorCode.FileMissing,
            $"{operation}: diretorio nao encontrado.",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
        FileNotFoundException => new LauncherException(
            LauncherErrorCode.FileMissing,
            $"{operation}: arquivo nao encontrado.",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
        IOException io when IsDiskFull(io) => new LauncherException(
            LauncherErrorCode.DiskError,
            $"{operation}: espaco em disco insuficiente.",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
        IOException => new LauncherException(
            LauncherErrorCode.IoError,
            $"{operation}: falha de entrada/saida de arquivo.",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
        System.Text.Json.JsonException json => new LauncherException(
            LauncherErrorCode.ManifestInvalid,
            $"{operation}: conteudo JSON invalido.",
            new Dictionary<string, string> { ["operation"] = operation },
            json),
        HttpRequestException http => new LauncherException(
            LauncherErrorCode.NetworkError,
            $"{operation}: falha de rede.",
            new Dictionary<string, string>
            {
                ["operation"] = operation,
                ["status"] = http.StatusCode?.ToString() ?? "unknown",
            },
            http),
        _ => new LauncherException(
            LauncherErrorCode.Unknown,
            $"{operation}: {exception.Message}",
            new Dictionary<string, string> { ["operation"] = operation },
            exception),
    };

    private static bool IsDiskFull(IOException exception)
    {
        // ENOSPC (28) no Unix; ERROR_DISK_FULL (112) e ERROR_HANDLE_DISK_FULL (39) no Windows.
        const int UnixNoSpaceLeft = 28;
        const int WindowsDiskFull = 112;
        const int WindowsHandleDiskFull = 39;

        return exception.HResult is UnixNoSpaceLeft or WindowsDiskFull or WindowsHandleDiskFull;
    }
}
