using System.Text.RegularExpressions;
using RedeNerd.Launcher.Core.Abstractions;

namespace RedeNerd.Launcher.Core.Infrastructure.Logging;

/// <summary>
/// Decorator de log que garante a regra de seguranca do Core: senha, token,
/// cookie, client secret e credencial nunca chegam ao sink.
///
/// <para>
/// E obrigatorio no caminho, nao lembranca de quem escreve o log: todo log do
/// Core passa por aqui antes de qualquer destino. Excecoes sao convertidas em
/// propriedades estruturadas (tipo, mensagem, stack) com o mesmo tratamento —
/// um <c>HttpRequestException</c> cuja mensagem carregue um
/// <c>Authorization</c> chega rasurado.
/// </para>
/// </summary>
public sealed partial class RedactingLauncherLog : ILauncherLog
{
    public const string RedactedValue = "[redigido]";

    private static readonly Regex[] SensitiveValuePatterns =
    [
        BearerPattern(),
        JwtPattern(),
        KeyValueSecretPattern(),
    ];

    private static readonly Regex SensitiveKeyPattern = SensitiveKeyRegex();

    private readonly ILauncherLog _inner;

    public RedactingLauncherLog(ILauncherLog inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    public void Log(
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        Exception? exception = null)
    {
        var safeProperties = properties is null
            ? null
            : properties.ToDictionary(
                static pair => pair.Key,
                pair => RedactObject(pair.Key, pair.Value));

        if (exception is not null)
        {
            safeProperties ??= new Dictionary<string, object?>();
            safeProperties["exception.type"] = exception.GetType().FullName;
            safeProperties["exception.message"] = Redact(exception.Message);
            safeProperties["exception.stack"] = Redact(exception.StackTrace ?? string.Empty);
        }

        _inner.Log(level, category, Redact(message), safeProperties, exception: null);
    }

    /// <summary>Aplicado tambem fora do decorator (ex.: diagnostico exportado).</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = text;
        foreach (var pattern in SensitiveValuePatterns)
        {
            result = pattern.Replace(result, static match =>
                match.Groups[1].Success
                    ? match.Groups[1].Value + RedactedValue
                    : RedactedValue);
        }

        return result;
    }

    private static object? RedactObject(string key, object? value)
    {
        if (SensitiveKeyPattern.IsMatch(key))
        {
            return value is null ? null : RedactedValue;
        }

        return value is string text ? Redact(text) : value;
    }

    [GeneratedRegex(@"(?i)(password|passwd|pwd|secret|token|authorization|auth|credential|cookie|api[-_]?key|client[-_]?id|bearer|session)\w*")]
    private static partial Regex SensitiveKeyRegex();

    [GeneratedRegex(@"(?i)(bearer\s+)[a-z0-9._\-]+")]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"eyJ[a-z0-9_\-]+\.[a-z0-9_\-]+\.[a-z0-9_\-]+", RegexOptions.IgnoreCase)]
    private static partial Regex JwtPattern();

    [GeneratedRegex(@"(?i)\b(password|passwd|access_token|refresh_token|client_secret|api_key|apikey|authorization)\b\s*[=:]\s*""?[^""&\s]+")]
    private static partial Regex KeyValueSecretPattern();
}
