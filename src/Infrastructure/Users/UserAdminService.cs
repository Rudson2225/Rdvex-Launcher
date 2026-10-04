using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Users;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Auth;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;

namespace RedeNerd.Infrastructure.Users;

/// <summary>
/// Account administration over PostgreSQL.
///
/// Three rules do the work here:
///
/// 1. **An administrator cannot demote themselves.** It is always possible to
///    recover a locked-out panel by promoting from the database, but it should not
///    be possible to do it by accident, and an admin token that can strip its own
///    authority is a privilege-escalation path for anything that steals one.
/// 2. **Changing credentials ends the sessions.** A deactivated account keeps
///    working until its refresh token expires otherwise, which defeats the point.
/// 3. **Every change is audited with the actor**, not just the target — a trail
///    that records "user X was changed" without "by whom" answers no question.
/// </summary>
public sealed class UserAdminService(
    RedeNerdDbContext db,
    IClock clock,
    ILogger<UserAdminService> logger) : IUserAdminService
{
    /// <summary>
    /// Page sizes are clamped rather than validated. A caller asking for 100 000 rows
    /// gets the ceiling, not a 400: the limit exists to keep one request from
    /// exhausting memory, and failing the request would be no safer.
    /// </summary>
    private const int MaxPageSize = 200;

    public async Task<UserPage> ListAsync(UserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);

        IQueryable<UserEntity> source = db.Users.AsNoTracking();

        if (!query.IncludeInactive)
        {
            source = source.Where(u => u.IsActive);
        }

        if (query.Role is { } role)
        {
            source = source.Where(u => u.Role == role);
        }

        if (query.RequiresTwoFactor is { } requiresTwoFactor)
        {
            source = requiresTwoFactor
                ? source.Where(u => u.TwoFactorMethod != TwoFactorMethod.None)
                : source.Where(u => u.TwoFactorMethod == TwoFactorMethod.None);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // Contains with a lowered pattern, and both sides lowered: "Ana" has to
            // find "ana", or search looks broken for anyone whose keyboard disagrees
            // with their habits.
            var pattern = UserNames.Normalize(query.Search);
            source = source.Where(u =>
                EF.Functions.ILike(u.UserName, $"%{pattern}%")
                || (u.DisplayName != null && EF.Functions.ILike(u.DisplayName, $"%{query.Search}%"))
                || (u.Email != null && EF.Functions.ILike(u.Email, $"%{pattern}%")));
        }

        var total = await source.CountAsync(cancellationToken);

        var rows = await source
            .OrderBy(u => u.UserName)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new UserPage([.. rows.Select(u => u.ToDomain())], total, page, pageSize);
    }

    public async Task<User?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Users
            .AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => u.ToDomain())
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<UserUpdateResult> UpdateAsync(
        Guid id,
        UserUpdate update,
        Guid actingUserId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
        if (user is null)
        {
            return UserUpdateResult.Fail(UserUpdateFailureReason.NotFound, "Conta não encontrada.");
        }

        var email = UserNames.NormalizeEmail(update.Email ?? user.Email);

        if (update.Email is not null)
        {
            if (email is not null && !UserNames.IsValidEmail(email))
            {
                return UserUpdateResult.Fail(UserUpdateFailureReason.InvalidInput, "E-mail inválido.");
            }

            if (email is not null && await db.Users.AnyAsync(u => u.Email == email && u.Id != id, cancellationToken))
            {
                return UserUpdateResult.Fail(UserUpdateFailureReason.EmailTaken, "Este e-mail já está em uso.");
            }
        }

        // Least privilege, enforced on the way in: an administrator can give up a
        // role, but not to themselves, and never a target account's to themselves.
        if (update.Role is { } newRole)
        {
            if (id == actingUserId && newRole != user.Role)
            {
                return UserUpdateResult.Fail(
                    UserUpdateFailureReason.SelfDemotion,
                    "Você não pode alterar o próprio papel. Peça a outro administrador.");
            }

            if (newRole == user.Role)
            {
                return UserUpdateResult.Ok(user.ToDomain());
            }

            Log.RoleChanged(logger, id, user.Role.ToString(), newRole.ToString(), actingUserId);
            user.Role = newRole;

            // Authority is stamped into every token at issue time, so a promotion
            // has to invalidate the tokens that were minted without it.
            user.SecurityStamp++;
        }

        if (update.DisplayName is { } displayName)
        {
            user.DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        }

        if (update.Email is not null)
        {
            user.Email = email;
        }

        if (update.AvatarUrl is { } avatarUrl)
        {
            user.AvatarUrl = string.IsNullOrWhiteSpace(avatarUrl) ? null : avatarUrl.Trim();
        }

        if (update.IsActive is { } isActive && isActive != user.IsActive)
        {
            user.IsActive = isActive;
            user.SecurityStamp++;
        }

        var now = clock.UtcNow;

        if (update.RevokeSessions || update.IsActive == false)
        {
            await db.RefreshTokens
                .Where(t => t.UserId == user.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, "admin-revoked"),
                    cancellationToken);
        }

        var actorName = await db.Users
            .Where(u => u.Id == actingUserId)
            .Select(u => u.UserName)
            .FirstOrDefaultAsync(cancellationToken);

        db.AuditLogs.Add(new AuditLogEntity
        {
            CreatedAt = now,
            UserId = actingUserId,
            UserName = actorName,
            Action = "admin.user_update",
            EntityType = nameof(UserEntity),
            EntityId = user.Id.ToString(),
            Success = true,
            FailureReason = null,
        });

        await db.SaveChangesAsync(cancellationToken);

        Log.UserUpdated(logger, user.Id, actingUserId);

        return UserUpdateResult.Ok(user.ToDomain());
    }

    public async Task<AuditLogPage> ListAuditAsync(AuditLogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);

        IQueryable<AuditLogEntity> source = db.AuditLogs.AsNoTracking();

        if (query.UserId is { } userId)
        {
            source = source.Where(a => a.UserId == userId);
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var action = query.Action.Trim().ToLowerInvariant();
            source = source.Where(a => EF.Functions.ILike(a.Action, $"%{action}%"));
        }

        if (query.OnlyFailures is { } onlyFailures)
        {
            source = onlyFailures ? source.Where(a => !a.Success) : source.Where(a => a.Success);
        }

        if (query.From is { } from)
        {
            source = source.Where(a => a.CreatedAt >= from);
        }

        if (query.To is { } to)
        {
            source = source.Where(a => a.CreatedAt <= to);
        }

        var total = await source.CountAsync(cancellationToken);

        // Newest first, then by id so that rows written in the same instant keep a
        // stable order — without the tiebreak, paging can show a row twice.
        var items = await source
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(a => new AuditLogEntry
            {
                Id = a.Id,
                CreatedAt = a.CreatedAt,
                UserId = a.UserId,
                UserName = a.UserName,
                Action = a.Action,
                EntityType = a.EntityType,
                EntityId = a.EntityId,
                Success = a.Success,
                FailureReason = a.FailureReason,
                IpAddress = a.IpAddress,
                CorrelationId = a.CorrelationId,
            })
            .ToListAsync(cancellationToken);

        return new AuditLogPage(items, total, page, pageSize);
    }
}
