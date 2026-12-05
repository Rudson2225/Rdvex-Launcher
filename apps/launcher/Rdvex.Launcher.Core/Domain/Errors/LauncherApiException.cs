using System.Net;

namespace Rdvex.Launcher.Core.Domain.Errors;

/// <summary>
/// Exceção tipada para erros de API HTTP do launcher.
/// </summary>
public sealed class LauncherApiException : Exception
{
    public HttpStatusCode StatusCode { get; }

    public string? Title { get; }

    public string? CorrelationId { get; }

    public LauncherApiException(HttpStatusCode statusCode, string title, string? correlationId = null)
        : base($"API error: {title} (HTTP {(int)statusCode})")
    {
        StatusCode = statusCode;
        Title = title;
        CorrelationId = correlationId;
    }

    public static LauncherApiException From(HttpRequestException ex, string operation)
    {
        return new LauncherApiException(
            ex.StatusCode ?? HttpStatusCode.InternalServerError,
            $"{operation}: falha de rede.",
            ex.StatusCode?.ToString().ToLowerInvariant() == "unknown" ? null : ex.StatusCode.ToString()
        );
    }
}