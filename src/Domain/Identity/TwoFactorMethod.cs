namespace RedeNerd.Domain.Identity;

public enum TwoFactorMethod
{
    None = 0,
    Totp = 1,
}

/// <summary>
/// An account. Deliberately free of persistence concerns: no password hash, no
/// EF navigation, no secret material. What the API needs to answer "who is this"
/// and "what may they do" is here; how it is stored is Infrastructure's business.
/// </summary>
public sealed record User
{
    public required Guid Id { get; init; }

    public required string UserName { get; init; }

    public string? Email { get; init; }

    public string? DisplayName { get; init; }

    public string? AvatarUrl { get; init; }

    public RoleName Role { get; init; } = RoleName.Viewer;

    public bool IsActive { get; init; } = true;

    public bool IsEmailConfirmed { get; init; }

    public TwoFactorMethod TwoFactorMethod { get; init; } = TwoFactorMethod.None;

    public DateTimeOffset? TwoFactorEnabledAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? LastLoginAt { get; init; }

    /// <summary>
    /// Consecutive failed logins. Reset on success; the lockout policy reads this.
    /// Kept server-side — a client that resets it by itself is a client-side-only lockout.
    /// </summary>
    public int FailedLoginCount { get; init; }

    public DateTimeOffset? LockedOutUntil { get; init; }

    public bool IsLockedOut(DateTimeOffset now) => LockedOutUntil is not null && LockedOutUntil > now;

    public bool RequiresTwoFactor => TwoFactorMethod != TwoFactorMethod.None;

    public IReadOnlyList<string> GrantedPermissions => Permissions.ForRole(Role);
}
