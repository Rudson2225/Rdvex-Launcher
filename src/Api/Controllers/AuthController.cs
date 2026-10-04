using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using RedeNerd.Api.Infrastructure;
using RedeNerd.Api.Middleware;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Auth;
using RedeNerd.Infrastructure.Authorization;

// The HTTP shapes and the Application commands deliberately share names: a
// register request is a register request at both layers. Aliasing one side makes
// the layer visible at every call site instead of relying on which `using` won.
using ApiLoginRequest = RedeNerd.Api.Contracts.LoginRequest;
using TwoFactorCodeRequest = RedeNerd.Api.Contracts.TwoFactorCodeRequest;
using ApiPasswordResetRequest = RedeNerd.Api.Contracts.PasswordResetRequest;
using ApiRegisterRequest = RedeNerd.Api.Contracts.RegisterRequest;
using ApiResetPasswordRequest = RedeNerd.Api.Contracts.ResetPasswordRequest;
using TwoFactorEnrollmentResponse = RedeNerd.Api.Contracts.TwoFactorEnrollmentResponse;
using TokenResponse = RedeNerd.Api.Contracts.TokenResponse;

namespace RedeNerd.Api.Controllers;

/// <summary>
/// The auth surface.
///
/// Controllers here are delegation only (§2.3): every decision — whether a
/// password is acceptable, how long a lockout lasts, whether a rotated token was
/// replayed — belongs to <see cref="IAuthService"/>. The same use cases are
/// reachable from the admin panel and from tests without an HTTP server in the way.
///
/// The controller as a whole requires a token; each public endpoint opts out
/// explicitly. A class-level [AllowAnonymous] would override the [Authorize] on
/// the 2FA actions below, and a silently anonymous 2FA endpoint is exactly the
/// kind of hole an analyzer warning is worth listening to.
///
/// What protects the public ones is the auth rate limiter on every route and the
/// escalating lockout inside the service.
/// </summary>
[ApiController]
[Route("api/auth")]
[Authorize(Policy = AuthorizationPolicies.Authenticated)]
public sealed class AuthController(IAuthService auth, IRequestContext request) : ControllerBase
{
    private const string RefreshCookieName = "rn_refresh";

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.Auth)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> Register([FromBody] ApiRegisterRequest requestBody, CancellationToken cancellationToken)
    {
        var result = await auth.RegisterAsync(
            new RegisterRequest
            {
                UserName = requestBody.UserName,
                Password = requestBody.Password,
                Email = requestBody.Email,
                DisplayName = requestBody.DisplayName,
                IpAddress = request.IpAddress,
                UserAgent = request.UserAgent,
            },
            cancellationToken);

        if (!result.Succeeded)
        {
            // The status comes from the reason enum, never from matching the
            // Portuguese text: a copy edit to a player-facing message must not be
            // able to turn a duplicate into a 400, or a validation error into a 409.
            return result.Reason switch
            {
                RegisterFailureReason.UserNameTaken or RegisterFailureReason.EmailTaken =>
                    Conflict(Problem(result.Error, "identidade-em-uso")),
                _ => BadRequest(Problem(result.Error, "registro-invalido")),
            };
        }

        return Created($"/api/users/{result.UserId}", new
        {
            userId = result.UserId,
            userName = result.UserName,
            emailConfirmationPending = result.EmailConfirmationPending,
        });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.Auth)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status423Locked)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<TokenResponse>> Login([FromBody] ApiLoginRequest body, CancellationToken cancellationToken)
    {
        var result = await auth.LoginAsync(
            new LoginRequest
            {
                UserName = body.UserName,
                Password = body.Password,
                TwoFactorCode = body.TwoFactorCode,
                IpAddress = request.IpAddress,
                UserAgent = request.UserAgent,
            },
            cancellationToken);

        if (result.Succeeded)
        {
            WriteRefreshCookie(result.Tokens!.RefreshToken, result.Tokens.RefreshTokenExpiresAt);
            return Ok(TokenResponse.From(result.Tokens, result.User!.GrantedPermissions));
        }

        return result.Reason switch
        {
            LoginFailureReason.AccountLocked => StatusCode(
                StatusCodes.Status423Locked,
                Problem(result.Error, "conta-bloqueada")),

            // 428 means "send the second factor" — a different answer from 401, so
            // the launcher knows to prompt for a code instead of asking for the
            // password again.
            LoginFailureReason.TwoFactorRequired => StatusCode(
                StatusCodes.Status428PreconditionRequired,
                Problem(result.Error, "dois-fatores-necessario")),

            _ => Unauthorized(Problem(result.Error, "credenciais-invalidas")),
        };
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.Auth)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<TokenResponse>> Refresh(CancellationToken cancellationToken)
    {
        var token = ReadRefreshToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            return Unauthorized(Problem("Sessão inexistente. Faça login novamente.", "sessao-invalida"));
        }

        var result = await auth.RefreshAsync(
            new RefreshRequest
            {
                RefreshToken = token,
                IpAddress = request.IpAddress,
                UserAgent = request.UserAgent,
            },
            cancellationToken);

        if (!result.Succeeded)
        {
            // Reuse means the family is dead. Clearing the cookie is the client half
            // of that decision; the service already did the server half.
            ClearRefreshCookie();

            return result.ReuseDetected
                ? Unauthorized(Problem(result.Error, "reuso-detectado"))
                : Unauthorized(Problem(result.Error, "sessao-invalida"));
        }

        WriteRefreshCookie(result.Tokens!.RefreshToken, result.Tokens.RefreshTokenExpiresAt);

        // Permissions are not repeated: they are a function of the role, the role
        // cannot change mid-session, and the client already has them.
        return Ok(new TokenResponse(result.Tokens.AccessToken, result.Tokens.AccessTokenExpiresAt, []));
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var token = ReadRefreshToken();
        if (!string.IsNullOrWhiteSpace(token))
        {
            await auth.LogoutAsync(
                new LogoutRequest { RefreshToken = token, IpAddress = request.IpAddress },
                cancellationToken);
        }

        // Always 204, token or no token: a logout that can fail is a logout a user
        // cannot rely on.
        ClearRefreshCookie();
        return NoContent();
    }

    [HttpPost("password-reset")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.Auth)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RequestPasswordReset(
        [FromBody] ApiPasswordResetRequest body,
        CancellationToken cancellationToken)
    {
        await auth.RequestPasswordResetAsync(
            new Application.Auth.PasswordResetRequest
            {
                EmailOrUserName = body.EmailOrUserName,
                IpAddress = request.IpAddress,
            },
            cancellationToken);

        // 202 with no detail either way. Saying "we sent a link" to an address with
        // no account turns this form into an account enumerator.
        return Accepted();
    }

    [HttpPost("password-reset/confirm")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.Auth)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfirmPasswordReset(
        [FromBody] ApiResetPasswordRequest body,
        CancellationToken cancellationToken)
    {
        var result = await auth.ResetPasswordAsync(
            new ResetPasswordConfirm
            {
                Token = body.Token,
                NewPassword = body.NewPassword,
                IpAddress = request.IpAddress,
            },
            cancellationToken);

        return result.Succeeded ? NoContent() : BadRequest(Problem(result.Error, "redefinicao-invalida"));
    }

    [HttpPost("two-factor/enroll")]
    [Authorize(Policy = AuthorizationPolicies.Authenticated)]
    [ProducesResponseType<TwoFactorEnrollmentResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TwoFactorEnrollmentResponse>> BeginTwoFactor(CancellationToken cancellationToken)
    {
        var enrollment = await auth.BeginTwoFactorEnrollmentAsync(UserId(), cancellationToken);

        return Ok(new TwoFactorEnrollmentResponse(
            enrollment.Secret,
            enrollment.EnrolmentUri,
            enrollment.RecoveryCodes,
            "Leia o QR code no seu aplicativo autenticador, digite o código gerado para confirmar. " +
            "Guarde os códigos de recuperação em local seguro: cada um serve uma única vez."));
    }

    [HttpPost("two-factor/confirm")]
    [Authorize(Policy = AuthorizationPolicies.Authenticated)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfirmTwoFactor([FromBody] TwoFactorCodeRequest body, CancellationToken cancellationToken)
    {
        var result = await auth.ConfirmTwoFactorEnrollmentAsync(UserId(), body.Code, cancellationToken);
        return result.Succeeded ? NoContent() : BadRequest(Problem(result.Error, "codigo-invalido"));
    }

    [HttpDelete("two-factor")]
    [Authorize(Policy = AuthorizationPolicies.Authenticated)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DisableTwoFactor([FromBody] TwoFactorCodeRequest body, CancellationToken cancellationToken)
    {
        var result = await auth.DisableTwoFactorAsync(UserId(), body.Code, cancellationToken);
        return result.Succeeded ? NoContent() : BadRequest(Problem(result.Error, "codigo-invalido"));
    }

    // ------------------------------------------------------------------- helpers

    private Guid UserId() => User.RequireUserId();

    private string? ReadRefreshToken() => Request.Cookies[RefreshCookieName];

    /// <summary>
    /// HttpOnly + Secure + SameSite=Strict (§11 control 6). The refresh token is a
    /// bearer credential: script access to it is exactly what it must not have, and
    /// Strict keeps it off cross-site requests entirely. The path is scoped to
    /// /api/auth so the cookie is not attached to catalogue reads.
    /// </summary>
    private void WriteRefreshCookie(string token, DateTimeOffset expiresAt) => Response.Cookies.Append(
        RefreshCookieName,
        token,
        new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Expires = expiresAt,
            Path = "/api/auth",
        });

    private void ClearRefreshCookie() => Response.Cookies.Delete(
        RefreshCookieName,
        new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/api/auth" });

    private static ProblemDetails Problem(string? detail, string type) => new()
    {
        Detail = detail,
        Type = $"https://redenerd.example/problemas/{type}",
        Title = type,
    };
}
