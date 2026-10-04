using Microsoft.Extensions.Logging;

namespace RedeNerd.Application.Providers;

/// <summary>
/// Source-generated log messages. The provider executor logs on every retry, which
/// is a hot path: a compiled delegate beats re-parsing a format string per call, and
/// it makes the message template and its parameter list type-checked at build time.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Debug,
        Message = "Aguardando {DelayMs}ms antes da próxima tentativa.")]
    public static partial void RetryDelay(ILogger logger, double delayMs);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Debug,
        Message = "Falha transitória em {ProviderId}.{Operation} (tentativa {Attempt}): {Reason}")]
    public static partial void TransientFailure(
        ILogger logger,
        string providerId,
        string operation,
        int attempt,
        string reason);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Information,
        Message = "Circuito de {ProviderId} fechado.")]
    public static partial void CircuitClosed(ILogger logger, string providerId);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Warning,
        Message = "Circuito de {ProviderId} aberto por {Duration}.")]
    public static partial void CircuitOpened(ILogger logger, string providerId, TimeSpan duration);
}
