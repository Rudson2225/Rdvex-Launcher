using RedeNerd.Api.Middleware;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Api.Infrastructure;

/// <summary>
/// The HTTP implementation of the request-context port.
///
/// The interface lives in Application because downloads, the resolver and the
/// provider clients all need to know who is calling and from where; the
/// implementation lives here because <c>HttpContext</c> does.
///
/// <see cref="IpAddress"/> is read from the connection, which by this point in the
/// pipeline has already been rewritten by the forwarded-headers middleware for the
/// configured proxy hops. That matters: it is the key of the lockout bucket and
/// the value written to the audit log, so an unrewritten value would bucket every
/// caller behind one proxy into a single account.
/// </summary>
internal sealed class HttpRequestContext(IHttpContextAccessor accessor) : IRequestContext
{
    public string? CorrelationId => accessor.HttpContext?.CorrelationId();

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent => accessor.HttpContext?.Request.Headers.UserAgent.ToString();

    public Guid? UserId
    {
        get
        {
            return accessor.HttpContext?.User.FindUserId();
        }
    }
}
