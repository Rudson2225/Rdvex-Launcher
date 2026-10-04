using System.ComponentModel.DataAnnotations;
using RedeNerd.Application.Auth;

namespace RedeNerd.Api.Contracts;

// Records, not classes with attributes scattered across the controller: the shape
// of a request is part of the API's public contract and belongs next to the rest of
// it. Validation runs through DataAnnotations so an invalid request never reaches
// the auth service — the service assumes it was given something shaped.

public sealed record RegisterRequest
{
    [Required]
    [StringLength(64, MinimumLength = 3)]
    public string UserName { get; init; } = string.Empty;

    [Required]
    [StringLength(256, MinimumLength = 12)]
    public string Password { get; init; } = string.Empty;

    [EmailAddress]
    [StringLength(320)]
    public string? Email { get; init; }

    [StringLength(128)]
    public string? DisplayName { get; init; }
}

public sealed record LoginRequest
{
    [Required]
    [StringLength(64)]
    public string UserName { get; init; } = string.Empty;

    [Required]
    [StringLength(256)]
    public string Password { get; init; } = string.Empty;

    [StringLength(16)]
    public string? TwoFactorCode { get; init; }
}

public sealed record RefreshRequest
{
    [Required]
    [StringLength(512)]
    public string RefreshToken { get; init; } = string.Empty;
}

public sealed record LogoutRequest
{
    [Required]
    [StringLength(512)]
    public string RefreshToken { get; init; } = string.Empty;
}

public sealed record PasswordResetRequest
{
    [Required]
    [StringLength(320)]
    public string EmailOrUserName { get; init; } = string.Empty;
}

public sealed record ResetPasswordRequest
{
    [Required]
    [StringLength(512)]
    public string Token { get; init; } = string.Empty;

    [Required]
    [StringLength(256, MinimumLength = 12)]
    public string NewPassword { get; init; } = string.Empty;
}

public sealed record TwoFactorCodeRequest
{
    [Required]
    [StringLength(16)]
    public string Code { get; init; } = string.Empty;
}

/// <summary>What the client receives after a successful login or refresh.</summary>
public sealed record TokenResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> GrantedPermissions)
{
    public static TokenResponse From(AuthTokens tokens, IReadOnlyList<string> permissions) =>
        new(tokens.AccessToken, tokens.AccessTokenExpiresAt, permissions);
}

/// <summary>2FA enrolment. The secret and the recovery codes are shown exactly once.</summary>
public sealed record TwoFactorEnrollmentResponse(
    string Secret,
    string EnrolmentUri,
    IReadOnlyList<string> RecoveryCodes,
    string Instructions);

public sealed record UserResponse(
    Guid Id,
    string UserName,
    string? Email,
    string? DisplayName,
    string? AvatarUrl,
    string Role,
    bool IsActive,
    bool IsEmailConfirmed,
    bool RequiresTwoFactor,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt,
    IReadOnlyList<string> Permissions);

/// <summary>
/// What a player may change about their own account. Deliberately a different type
/// from the admin update: the admin one carries Role and IsActive, and a type that
/// carries fields the endpoint ignores is a type waiting to be bound by accident.
/// </summary>
public sealed record UpdateSelfRequest
{
    [StringLength(128)]
    public string? DisplayName { get; init; }

    [EmailAddress]
    [StringLength(320)]
    public string? Email { get; init; }

    [StringLength(512)]
    public string? AvatarUrl { get; init; }
}

/// <summary>What an administrator may change about any account.</summary>
public sealed record UpdateUserRequest
{
    [StringLength(128)]
    public string? DisplayName { get; init; }

    [EmailAddress]
    [StringLength(320)]
    public string? Email { get; init; }

    [StringLength(512)]
    public string? AvatarUrl { get; init; }

    public RedeNerd.Domain.Identity.RoleName? Role { get; init; }

    public bool? IsActive { get; init; }

    public bool RevokeSessions { get; init; }
}

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

/// <summary>A row in the admin audit view.</summary>
public sealed record AuditLogResponse(
    long Id,
    DateTimeOffset CreatedAt,
    Guid? UserId,
    string? UserName,
    string Action,
    string? EntityType,
    string? EntityId,
    bool Success,
    string? FailureReason,
    string? IpAddress,
    string? CorrelationId);

public static class UserResponseMapper
{
    /// <summary>Domain account → API shape. One place, so no endpoint can leak a field by accident.</summary>
    public static UserResponse From(Domain.Identity.User user) => new(
        user.Id,
        user.UserName,
        user.Email,
        user.DisplayName,
        user.AvatarUrl,
        user.Role.ToString(),
        user.IsActive,
        user.IsEmailConfirmed,
        user.RequiresTwoFactor,
        user.CreatedAt,
        user.LastLoginAt,
        user.GrantedPermissions);
}
