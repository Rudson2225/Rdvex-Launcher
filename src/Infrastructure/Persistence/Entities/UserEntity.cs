using RedeNerd.Domain.Identity;

namespace RedeNerd.Infrastructure.Persistence.Entities;

/// <summary>
/// Persistence shape of an account.
///
/// Separate from the domain <see cref="User"/> on purpose: the domain record is
/// immutable and knows nothing about storage, while this type is a mutable POCO
/// that EF Core can track and that can hold what the domain has no business
/// knowing — the password hash, the TOTP secret, lockout counters. Nothing above
/// Infrastructure ever sees this type.
/// </summary>
public sealed class UserEntity
{
    public Guid Id { get; set; }

    /// <summary>Lower-cased. Unique; the login path and the unique index agree on the form.</summary>
    public required string UserName { get; set; }

    /// <summary>Lower-cased. Unique when present; null means the account has no email.</summary>
    public string? Email { get; set; }

    public string? DisplayName { get; set; }

    public string? AvatarUrl { get; set; }

    public RoleName Role { get; set; } = RoleName.Viewer;

    public bool IsActive { get; set; } = true;

    public bool IsEmailConfirmed { get; set; }

    /// <summary>Argon2id payload, or the legacy PBKDF2 payload. Never leaves the server.</summary>
    public required string PasswordHash { get; set; }

    public DateTimeOffset? PasswordChangedAt { get; set; }

    public TwoFactorMethod TwoFactorMethod { get; set; } = TwoFactorMethod.None;

    /// <summary>Base32 TOTP shared secret. Null unless the method is Totp.</summary>
    public string? TwoFactorSecret { get; set; }

    /// <summary>
    /// A secret handed to the authenticator app but not yet proven to work.
    ///
    /// Re-enrolment has to keep the live secret in <see cref="TwoFactorSecret"/>
    /// until the new one is confirmed. Overwriting it at the start of enrolment
    /// would mean anyone holding a stolen access token could begin a new enrolment
    /// and leave the account with no working second factor — the factor is gone
    /// before the attacker has even proven they control the new one.
    /// </summary>
    public string? PendingTwoFactorSecret { get; set; }

    /// <summary>
    /// When the pending enrolment started. It is the cut-off that tells a Confirm
    /// which recovery codes belong to the new secret and which belong to the one
    /// still in force, so a re-enrolment does not silently invalidate the codes
    /// that were protecting the account until now.
    /// </summary>
    public DateTimeOffset? PendingTwoFactorStartedAt { get; set; }

    public DateTimeOffset? TwoFactorEnabledAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }

    public int FailedLoginCount { get; set; }

    public DateTimeOffset? LockedOutUntil { get; set; }

    /// <summary>Incremented on every credential or 2FA change, so older JWTs stop validating.</summary>
    public int SecurityStamp { get; set; }

    public List<RefreshTokenEntity> RefreshTokens { get; set; } = [];

    public List<TwoFactorRecoveryCodeEntity> RecoveryCodes { get; set; } = [];

    /// <summary>Server-side lockout: a client that resets its own counter proves nothing.</summary>
    public bool IsLockedOut(DateTimeOffset now) => LockedOutUntil is not null && LockedOutUntil > now;

    public bool RequiresTwoFactor => TwoFactorMethod != TwoFactorMethod.None;

    public User ToDomain() => new()
    {
        Id = Id,
        UserName = UserName,
        Email = Email,
        DisplayName = DisplayName,
        AvatarUrl = AvatarUrl,
        Role = Role,
        IsActive = IsActive,
        IsEmailConfirmed = IsEmailConfirmed,
        TwoFactorMethod = TwoFactorMethod,
        TwoFactorEnabledAt = TwoFactorEnabledAt,
        CreatedAt = CreatedAt,
        LastLoginAt = LastLoginAt,
        FailedLoginCount = FailedLoginCount,
        LockedOutUntil = LockedOutUntil,
    };
}

/// <summary>
/// One refresh token. Rotating and single-use: a successful refresh revokes the
/// token that was presented and issues a new one in the same family.
///
/// <see cref="TokenHash"/> is a SHA-256 of the token, never the token itself — a
/// database leak must not yield usable credentials.
/// </summary>
public sealed class RefreshTokenEntity
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public UserEntity User { get; set; } = null!;

    public required string TokenHash { get; set; }

    /// <summary>
    /// Groups every token descended from one login. Reuse of an already-revoked
    /// token revokes the whole family: either the client is buggy or an attacker
    /// has a stolen token, and both cases invalidate the lineage.
    /// </summary>
    public required Guid FamilyId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RevokedReason { get; set; }

    /// <summary>Set when this token was replaced by its successor, to make reuse explicit.</summary>
    public DateTimeOffset? RotatedToAt { get; set; }

    public string? CreatedFromIp { get; set; }

    public string? UserAgent { get; set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}

/// <summary>
/// A single-use recovery code, stored hashed like a password. Issued when the
/// account enables TOTP and consumed when the player has no authenticator.
/// </summary>
public sealed class TwoFactorRecoveryCodeEntity
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public UserEntity User { get; set; } = null!;

    public required string CodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>
/// A password-reset request. Kept server-side, single-use and time-boxed so a
/// leaked reset mail cannot be replayed.
/// </summary>
public sealed class PasswordResetTokenEntity
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public UserEntity User { get; set; } = null!;

    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RequestedFromIp { get; set; }
}
