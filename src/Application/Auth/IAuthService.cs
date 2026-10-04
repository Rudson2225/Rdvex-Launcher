using RedeNerd.Domain.Identity;

namespace RedeNerd.Application.Auth;

/// <summary>
/// The auth use cases as the rest of the system sees them.
///
/// Defined in Application, implemented in Infrastructure, because the rules here
/// are business rules: what "reuse of a rotated token" means, when a lockout
/// escalates, which permission a role holds. They are reachable identically from
/// the API, from the admin panel and from a test, and none of them mention HTTP.
/// </summary>
public interface IAuthService
{
    Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken);

    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Exchanges a refresh token for a new pair. The presented token is revoked and
    /// replaced; presenting a token that was already rotated away is treated as
    /// theft and kills the whole family.
    /// </summary>
    Task<RefreshResult> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken);

    Task LogoutAsync(LogoutRequest request, CancellationToken cancellationToken);

    /// <summary>Starts a password reset. Always reports the same thing to the caller.</summary>
    Task RequestPasswordResetAsync(PasswordResetRequest request, CancellationToken cancellationToken);

    Task<ResetPasswordResult> ResetPasswordAsync(ResetPasswordConfirm request, CancellationToken cancellationToken);

    /// <summary>Starts 2FA enrolment, returning the secret and recovery codes.</summary>
    Task<TwoFactorEnrollment> BeginTwoFactorEnrollmentAsync(Guid userId, CancellationToken cancellationToken);

    Task<ConfirmTwoFactorEnrollmentResult> ConfirmTwoFactorEnrollmentAsync(
        Guid userId,
        string code,
        CancellationToken cancellationToken);

    Task<DisableTwoFactorResult> DisableTwoFactorAsync(Guid userId, string code, CancellationToken cancellationToken);
}

// ------------------------------------------------------------------ requests

public sealed record RegisterRequest
{
    public required string UserName { get; init; }

    public required string Password { get; init; }

    public string? Email { get; init; }

    public string? DisplayName { get; init; }

    public string? IpAddress { get; init; }

    public string? UserAgent { get; init; }
}

public sealed record LoginRequest
{
    public required string UserName { get; init; }

    public required string Password { get; init; }

    /// <summary>Second factor, when the account has one. Never logged.</summary>
    public string? TwoFactorCode { get; init; }

    public string? IpAddress { get; init; }

    public string? UserAgent { get; init; }
}

public sealed record RefreshRequest
{
    public required string RefreshToken { get; init; }

    public string? IpAddress { get; init; }

    public string? UserAgent { get; init; }
}

public sealed record LogoutRequest
{
    public required string RefreshToken { get; init; }

    public string? IpAddress { get; init; }
}

public sealed record PasswordResetRequest
{
    public required string EmailOrUserName { get; init; }

    public string? IpAddress { get; init; }
}

public sealed record ResetPasswordConfirm
{
    public required string Token { get; init; }

    public required string NewPassword { get; init; }

    public string? IpAddress { get; init; }
}

// ------------------------------------------------------------------- results

/// <summary>Why a login failed, in terms the auth service can act on internally.</summary>
public enum LoginFailureReason
{
    None = 0,
    InvalidCredentials = 1,
    AccountLocked = 2,
    AccountDisabled = 3,
    TwoFactorRequired = 4,
    TwoFactorInvalid = 5,
}

/// <summary>
/// The credential pair handed to a client. The refresh token is opaque and lives
/// in an HttpOnly cookie (§11 control 6); the access token is short-lived and held
/// in memory by the launcher, never in local storage.
/// </summary>
public sealed record AuthTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public enum RegisterFailureReason
{
    None = 0,
    InvalidInput = 1,
    UserNameTaken = 2,
    EmailTaken = 3,
}

public sealed record RegisterResult
{
    public bool Succeeded { get; init; }

    public RegisterFailureReason Reason { get; init; }

    public string? Error { get; init; }

    public Guid UserId { get; init; }

    public string? UserName { get; init; }

    /// <summary>
    /// True when the account carries an address that still has to be proven. It
    /// does not block sign-in, and no confirmation token is minted without a
    /// delivery channel to carry it.
    /// </summary>
    public bool EmailConfirmationPending { get; init; }

    public static RegisterResult Fail(RegisterFailureReason reason, string error) => new()
    {
        Succeeded = false,
        Reason = reason,
        Error = error,
    };

    public static RegisterResult Ok(Guid userId, string userName, bool emailConfirmationPending) => new()
    {
        Succeeded = true,
        UserId = userId,
        UserName = userName,
        EmailConfirmationPending = emailConfirmationPending,
    };
}

public sealed record LoginResult
{
    public bool Succeeded { get; init; }

    public LoginFailureReason Reason { get; init; }

    /// <summary>Plain Portuguese, safe to show. The reason enum stays server-side.</summary>
    public string? Error { get; init; }

    public AuthTokens? Tokens { get; init; }

    public User? User { get; init; }

    public DateTimeOffset? RetryAfter { get; init; }

    public static LoginResult Fail(LoginFailureReason reason, string error, DateTimeOffset? retryAfter = null) => new()
    {
        Succeeded = false,
        Reason = reason,
        Error = error,
        RetryAfter = retryAfter,
    };

    public static LoginResult TwoFactorRequired() => new()
    {
        Succeeded = false,
        Reason = LoginFailureReason.TwoFactorRequired,
        Error = "Informe o código do seu aplicativo autenticador para continuar.",
    };

    public static LoginResult Ok(User user, AuthTokens tokens) => new()
    {
        Succeeded = true,
        User = user,
        Tokens = tokens,
    };
}

public sealed record RefreshResult
{
    public bool Succeeded { get; init; }

    /// <summary>
    /// True when the presented token had already been rotated away, i.e. a stolen
    /// token was replayed. The client must drop its session; the family is dead.
    /// </summary>
    public bool ReuseDetected { get; init; }

    public string? Error { get; init; }

    public AuthTokens? Tokens { get; init; }

    public static RefreshResult Fail(string error, bool reuseDetected = false) => new()
    {
        Succeeded = false,
        Error = error,
        ReuseDetected = reuseDetected,
    };

    public static RefreshResult Ok(AuthTokens tokens) => new() { Succeeded = true, Tokens = tokens };
}

public sealed record LogoutResult
{
    public bool Succeeded { get; init; }

    /// <summary>How many sessions were ended. Revoking a family kills all of them.</summary>
    public int RevokedCount { get; init; }
}

public sealed record PasswordResetResult
{
    /// <summary>
    /// Present only when the caller is already authenticated and privileged enough
    /// to see it; otherwise null and the caller is told nothing.
    /// </summary>
    public string? Token { get; init; }

    public bool Accepted { get; init; } = true;
}

public sealed record ResetPasswordResult
{
    public bool Succeeded { get; init; }

    public string? Error { get; init; }

    public static ResetPasswordResult Fail(string error) => new() { Succeeded = false, Error = error };

    public static ResetPasswordResult Ok() => new() { Succeeded = true };
}

public sealed record TwoFactorEnrollment(string Secret, string EnrolmentUri, IReadOnlyList<string> RecoveryCodes);

public sealed record ConfirmTwoFactorEnrollmentResult
{
    public bool Succeeded { get; init; }

    public string? Error { get; init; }

    public static ConfirmTwoFactorEnrollmentResult Fail(string error) => new() { Succeeded = false, Error = error };

    public static ConfirmTwoFactorEnrollmentResult Ok() => new() { Succeeded = true };
}

public sealed record DisableTwoFactorResult
{
    public bool Succeeded { get; init; }

    public string? Error { get; init; }

    public static DisableTwoFactorResult Fail(string error) => new() { Succeeded = false, Error = error };

    public static DisableTwoFactorResult Ok() => new() { Succeeded = true };
}
