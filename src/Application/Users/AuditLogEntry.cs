using RedeNerd.Domain.Identity;

namespace RedeNerd.Application.Users;

/// <summary>How a caller asked to see a list of accounts.</summary>
public sealed record UserQuery
{
    /// <summary>Free text over user name, display name and e-mail. Null means no filter.</summary>
    public string? Search { get; init; }

    public RoleName? Role { get; init; }

    /// <summary>Restrict to accounts that do or do not have a second factor.</summary>
    public bool? RequiresTwoFactor { get; init; }

    public bool IncludeInactive { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 25;
}

public sealed record UserPage(IReadOnlyList<User> Items, int Total, int Page, int PageSize);

/// <summary>What an administrator may change about an account.</summary>
public sealed record UserUpdate
{
    public string? DisplayName { get; init; }

    public string? Email { get; init; }

    public string? AvatarUrl { get; init; }

    /// <summary>Null leaves the role alone; setting it is the only way to grant authority.</summary>
    public RoleName? Role { get; init; }

    /// <summary>Null leaves the account's active state alone.</summary>
    public bool? IsActive { get; init; }

    /// <summary>Also ends every session the account holds.</summary>
    public bool RevokeSessions { get; init; }
}

public enum UserUpdateFailureReason
{
    None = 0,
    NotFound = 1,
    InvalidInput = 2,
    EmailTaken = 3,
    SelfDemotion = 4,
}

public sealed record UserUpdateResult
{
    public bool Succeeded { get; init; }

    public UserUpdateFailureReason Reason { get; init; }

    public string? Error { get; init; }

    public User? User { get; init; }

    public static UserUpdateResult Fail(UserUpdateFailureReason reason, string error) => new()
    {
        Succeeded = false,
        Reason = reason,
        Error = error,
    };

    public static UserUpdateResult Ok(User user) => new() { Succeeded = true, User = user };
}

/// <summary>One row of the audit trail, as the admin surface shows it.</summary>
public sealed record AuditLogEntry
{
    public long Id { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? UserId { get; init; }

    public string? UserName { get; init; }

    public required string Action { get; init; }

    public string? EntityType { get; init; }

    public string? EntityId { get; init; }

    public bool Success { get; init; }

    public string? FailureReason { get; init; }

    public string? IpAddress { get; init; }

    public string? CorrelationId { get; init; }
}

public sealed record AuditLogQuery
{
    public Guid? UserId { get; init; }

    public string? Action { get; init; }

    public bool? OnlyFailures { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 50;
}

public sealed record AuditLogPage(IReadOnlyList<AuditLogEntry> Items, int Total, int Page, int PageSize);

/// <summary>
/// Account administration and the audit trail.
///
/// The interface is in Application because the rules are business rules: who may
/// not demote themselves, what a deactivation has to do to the account's sessions.
/// An HTTP controller that decided any of that would put the rule where only one
/// caller can reach it.
/// </summary>
public interface IUserAdminService
{
    Task<UserPage> ListAsync(UserQuery query, CancellationToken cancellationToken);

    Task<User?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<UserUpdateResult> UpdateAsync(Guid id, UserUpdate update, Guid actingUserId, CancellationToken cancellationToken);

    Task<AuditLogPage> ListAuditAsync(AuditLogQuery query, CancellationToken cancellationToken);
}
