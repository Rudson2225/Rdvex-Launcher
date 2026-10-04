using System.Threading.RateLimiting;
using System.Security.Claims;
using RedeNerd.Infrastructure.Security;
using Microsoft.AspNetCore.RateLimiting;

namespace RedeNerd.Api.Infrastructure;

/// <summary>
/// Named rate-limit policies (§11 control 5).
///
/// Two tiers, and the distinction is deliberate. The global limiter protects
/// ordinary reads from an unbounded client. The auth limiter is per-IP and much
/// tighter, because the endpoints under it are the ones an attacker actually
/// wants: login, refresh and password reset all take a credential.
///
/// Both are per-IP on purpose. A global limit is a denial-of-service waiting to
/// happen — one client exhausting the budget for everybody else.
/// </summary>
public static class RateLimitingPolicies
{
    public const string Global = "global";

    public const string Auth = "auth";

    /// <summary>Permit ceiling for a general API client.</summary>
    public const int GlobalPermitsPerMinute = 300;

    /// <summary>
    /// Login/refresh/reset attempts per IP per window. Low, because a legitimate
    /// client authenticates a handful of times and refreshes once a quarter hour.
    /// The escalating lockout in the auth service is the second line; this is the
    /// first, and it costs an attacker nothing to hit.
    /// </summary>
    public const int AuthPermitsPerMinute = 20;

    public static void AddRedeNerdRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    PartitionKey(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = GlobalPermitsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));

            options.AddPolicy(Auth, context => RateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = configuration.GetValue("RateLimiting:AuthPermitsPerMinute", AuthPermitsPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });
    }

    /// <summary>
    /// Bucket by authenticated user when there is one, by IP otherwise.
    ///
    /// A shared NAT — a school, a café, a whole office behind one address — must
    /// not have its members rate-limit each other. But an attacker with a stolen
    /// token should not get a fresh budget by rotating addresses, so an identified
    /// caller is tracked as themselves.
    /// </summary>
    private static string PartitionKey(HttpContext context) =>
        context.User.FindFirstValue(JwtClaimNames.Subject)
        ?? context.Connection.RemoteIpAddress?.ToString()
        ?? "desconhecido";
}
