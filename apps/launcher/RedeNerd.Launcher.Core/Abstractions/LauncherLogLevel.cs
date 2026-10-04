namespace RedeNerd.Launcher.Core.Abstractions;

public enum LauncherLogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>
/// Logging estruturado do Core, sem dependencia de nenhum pacote de log.
///
/// <para>
/// Regra inegociavel: senha, token, client secret, cookie e credencial nunca
/// entram em mensagem nem propriedade. Quem garante isso e o decorator
/// <c>RedactingLauncherLog</c>, que rasura valores suspeitos antes de repassar
/// ao sink do host — a protecao e obrigatoria no caminho, nao lembranca de quem
/// escreve o log.
/// </para>
/// </summary>
public interface ILauncherLog
{
    void Log(
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        Exception? exception = null);
}

public static class LauncherLogExtensions
{
    public static void Debug(this ILauncherLog log, string category, string message) =>
        log.Log(LauncherLogLevel.Debug, category, message);

    public static void Info(this ILauncherLog log, string category, string message) =>
        log.Log(LauncherLogLevel.Info, category, message);

    public static void Warning(this ILauncherLog log, string category, string message) =>
        log.Log(LauncherLogLevel.Warning, category, message);

    public static void Error(this ILauncherLog log, string category, string message, Exception? exception = null) =>
        log.Log(LauncherLogLevel.Error, category, message, properties: null, exception: exception);

    public static void Debug(this ILauncherLog log, string category, string message, IReadOnlyDictionary<string, object?> properties) =>
        log.Log(LauncherLogLevel.Debug, category, message, properties);

    public static void Info(this ILauncherLog log, string category, string message, IReadOnlyDictionary<string, object?> properties) =>
        log.Log(LauncherLogLevel.Info, category, message, properties);

    public static void Warning(this ILauncherLog log, string category, string message, IReadOnlyDictionary<string, object?> properties) =>
        log.Log(LauncherLogLevel.Warning, category, message, properties);

    public static void Error(this ILauncherLog log, string category, string message, IReadOnlyDictionary<string, object?> properties, Exception? exception = null) =>
        log.Log(LauncherLogLevel.Error, category, message, properties, exception);
}

/// <summary>Sink que descarta tudo. Default do Core: log e opcional, nunca obrigatorio.</summary>
public sealed class NullLauncherLog : ILauncherLog
{
    public static NullLauncherLog Instance { get; } = new();

    private NullLauncherLog()
    {
    }

    public void Log(
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        Exception? exception = null)
    {
    }
}
