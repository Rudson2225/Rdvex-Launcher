using System.Security.Claims;
using RedeNerd.Infrastructure.Security;

namespace RedeNerd.Api.Infrastructure;

/// <summary>
/// Reading the caller's id from the token, in one place.
///
/// The issuer writes the subject as <c>sub</c> and inbound claim mapping is switched
/// off (<c>MapInboundClaims = false</c>), so the long <see cref="ClaimTypes.NameIdentifier"/>
/// URI is deliberately absent from the principal. Looking for it anyway fails at run
/// time, not compile time: the token is valid, the endpoint is authorised, and the
/// request still dies with "no identity claim" — which is how a signed-in player ends
/// up getting a 500 from an endpoint that should have worked.
///
/// Everything that needs the caller's id goes through here so the claim name cannot
/// drift from the issuer again.
/// </summary>
public static class ClaimsPrincipalExtensions
{
    /// <summary>The caller's user id, or <c>null</c> when the token carries no subject.</summary>
    public static Guid? FindUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(JwtClaimNames.Subject)?.Value, out var id) ? id : null;

    /// <summary>
    /// The caller's user id, for an endpoint already behind a policy that requires one.
    ///
    /// A policy that admits a token without a subject is a misconfiguration, not a user
    /// error, so this is deliberately loud: the alternative is silently acting on a
    /// default or on nobody.
    /// </summary>
    public static Guid RequireUserId(this ClaimsPrincipal principal) =>
        principal.FindUserId()
        ?? throw new InvalidOperationException(
            "A política exige um token com claim de identidade ('sub'), que não veio na requisição.");
}
