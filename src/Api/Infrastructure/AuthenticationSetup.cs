using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Authorization;
using RedeNerd.Infrastructure.Options;
using RedeNerd.Infrastructure.Security;

namespace RedeNerd.Api.Infrastructure;

/// <summary>
/// JWT bearer authentication and the permission policies.
///
/// Two decisions worth stating:
///
/// * **The role claim is the only authority a token carries.** A token does not
///   assert which permissions it holds; the server maps the role to permissions
///   through the Domain table. A client cannot hand itself authority.
/// * **Every permission gets a named policy, registered from
///   <see cref="Permissions.All"/> rather than from a hand-written list.** The
///   list would drift; the table cannot.
/// </summary>
public static class AuthenticationSetup
{
    public static IServiceCollection AddRedeNerdAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // The configuration argument is accepted so the call site reads the same as
        // every other Add* in the composition root; the JWT section is bound by
        // AddInfrastructure, which owns the options types.
        _ = configuration;

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        // The bearer options are configured from the options system, not from a
        // captured section of IConfiguration.
        //
        // Reading the section inline — in the AddJwtBearer callback — looks simpler
        // and is a trap: at that point the configuration is only half-built, and a
        // host that adds its own configuration sources later (the integration test
        // host does exactly that) has not contributed its signing key yet. The API
        // then starts with a key that was never meant to be used, or fails to start
        // at all. Resolving IOptions<JwtOptions> defers the read until first use, by
        // which time every source is present.
        services
            .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) => Apply(bearer, jwt.Value));

        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthorizationPolicies.Authenticated, policy =>
                policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser());

            // A player: any signed-in account. The launcher's read-only surface.
            options.AddPolicy(AuthorizationPolicies.Player, policy =>
                policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser());

            // Any staff role. A coarse gate for the admin surface's entry points; the
            // individual actions still demand their own permission.
            options.AddPolicy(AuthorizationPolicies.Staff, policy =>
                policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser()
                    .RequireRole(
                        nameof(RoleName.SuperAdmin),
                        nameof(RoleName.Admin),
                        nameof(RoleName.Moderator),
                        nameof(RoleName.Developer),
                        nameof(RoleName.Support)));

            foreach (var permission in Permissions.All)
            {
                options.AddPolicy(permission, policy => policy
                    .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement(permission)));
            }
        });

        return services;
    }

    /// <summary>
    /// Applies the JWT policy. Kept as a named method because "what a token must
    /// satisfy to be believed" is a security decision, and it should be readable in
    /// one place rather than assembled inline.
    /// </summary>
    private static void Apply(JwtBearerOptions bearer, JwtOptions jwt)
    {
        bearer.MapInboundClaims = false;
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(jwt.SigningKey!)),
            ValidateLifetime = true,

            // Zero clock skew. A server a minute fast is a reason to fix the clock;
            // silently accepting a minute of leeway is a reason an expired token
            // keeps working.
            ClockSkew = TimeSpan.Zero,

            // The subject, under the name the issuer actually writes. Mapping is off,
            // so the long ClaimTypes URI is not in the token and asking for it would
            // leave every authenticated principal without a name.
            NameClaimType = JwtClaimNames.Subject,
            RoleClaimType = JwtClaimNames.Role,
        };

        // A problem document, never the token. Echoing the rejected token back in an
        // error body turns the failure path into a reflection channel.
        bearer.Events = new JwtBearerEvents
        {
            OnChallenge = context =>
            {
                context.HandleResponse();

                if (context.Response.HasStarted)
                {
                    return Task.CompletedTask;
                }

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/problem+json";

                return context.Response.WriteAsJsonAsync(new
                {
                    type = "https://redenerd.example/problemas/token-invalido",
                    title = "token-invalido",
                    status = StatusCodes.Status401Unauthorized,
                    detail = "Token ausente, expirado ou inválido.",
                });
            },
        };
    }
}
