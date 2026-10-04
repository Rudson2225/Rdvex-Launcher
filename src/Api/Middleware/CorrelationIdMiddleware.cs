using Serilog.Context;

namespace RedeNerd.Api.Middleware;

/// <summary>
/// Assigns every request a correlation id and makes it ambient for the request's
/// lifetime.
///
/// The id is taken from the inbound <c>X-Correlation-Id</c> when present so a
/// launcher-side id survives into the server logs, and generated otherwise. Either
/// way the same value appears in the response header, in every log line, and in the
/// problem-details body, so a player reporting a failure gives support something
/// that actually locates the failure.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-Id";

    private static readonly string LogContextProperty = "CorrelationId";

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var correlationId = ResolveCorrelationId(context);

        context.Items[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        using (LogContext.PushProperty(LogContextProperty, correlationId))
        {
            await next(context).ConfigureAwait(false);
        }
    }

    private static string ResolveCorrelationId(HttpContext context)
    {
        var incoming = context.Request.Headers[HeaderName].ToString();

        // A client-supplied value is only used when it is shaped like an id. An
        // unbounded, attacker-controlled string would end up in every log line for
        // that request, which is a cheap log-injection and storage-amplification
        // vector.
        if (!string.IsNullOrWhiteSpace(incoming) && incoming.Length <= 64 && IsSafe(incoming))
        {
            return incoming;
        }

        return Guid.NewGuid().ToString("N");
    }

    private static bool IsSafe(string value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}

public static class HttpContextCorrelationExtensions
{
    public const string ItemKey = "X-Correlation-Id";

    public static string CorrelationId(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Items.TryGetValue(ItemKey, out var value) && value is string id
            ? id
            : context.TraceIdentifier;
    }
}
