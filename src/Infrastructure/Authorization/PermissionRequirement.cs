using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RedeNerd.Domain.Identity;

namespace RedeNerd.Infrastructure.Authorization;

/// <summary>
/// Turns the role in a validated token into the permissions it grants.
///
/// <see cref="RoleName"/> is the only authority a token carries, and the grant
/// table lives in the Domain — so changing what a role may do is a Domain change
/// with its own tests, not a scattering of string comparisons across controllers.
/// </summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// The one authorization handler in the system.
///
/// Note what it reads: the role claim. It does not read a permission claim,
/// because a permission claim would let a client assert authority it was not
/// granted. The server decides what a role means; the client only says who it is.
/// </summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        var roleValue = context.User.FindFirstValue(ClaimTypes.Role)
            ?? context.User.FindFirstValue("role");

        if (Enum.TryParse<RoleName>(roleValue, ignoreCase: true, out var role)
            && Permissions.ForRole(role).Contains(requirement.Permission, StringComparer.Ordinal))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Named policies, one per permission, plus the two coarse gates.
///
/// A controller names a policy, never a role. That is the difference between
/// "this endpoint needs to read providers" and "this endpoint is for admins":
/// the first survives an admin being created tomorrow, the second breaks when it is.
/// </summary>
public static class AuthorizationPolicies
{
    /// <summary>Requires a valid, non-expired access token. No role implied.</summary>
    public const string Authenticated = "authenticated";

    /// <summary>
    /// A player account. The launcher calls this: a signed-in user reading
    /// catalogue data and their own profile, and nothing else (§11 control 18).
    /// </summary>
    public const string Player = "player";

    /// <summary>Any staff role. Coarse gate for the admin surface's entry points.</summary>
    public const string Staff = "staff";

    // The policy name is the permission string itself, not a computed alias.
    //
    // Attribute arguments have to be compile-time constants, so a policy named by
    // a method call — "perm:" + permission — cannot be referenced from
    // [Authorize(Policy = ...)] at all. Naming the policy after the permission
    // removes the translation step entirely, and it means a policy name in a
    // controller is literally the authority being demanded.
}
