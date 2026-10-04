using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RedeNerd.Api.Infrastructure;
using RedeNerd.Api.Contracts;
using RedeNerd.Application.Users;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Authorization;
using AuditLogResponse = RedeNerd.Api.Contracts.AuditLogResponse;

namespace RedeNerd.Api.Controllers;

/// <summary>
/// The administrative surface.
///
/// Every action names a permission, never a role, and the permission policies are
/// what make a player token useless here even if a route is added by mistake: a
/// player holds no write permission at all, and a new admin endpoint without an
/// attribute is refused by the controller-level policy rather than served.
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = AuthorizationPolicies.Staff)]
public sealed class AdminController(IUserAdminService users) : ControllerBase
{
    [HttpGet("users/{id:guid}")]
    [Authorize(Policy = Permissions.UsersRead)]
    public async Task<ActionResult<UserResponse>> GetUser(Guid id, CancellationToken cancellationToken)
    {
        var user = await users.GetAsync(id, cancellationToken);
        return user is null ? NotFound() : Ok(UserResponseMapper.From(user));
    }

    [HttpPatch("users/{id:guid}")]
    [Authorize(Policy = Permissions.UsersWrite)]
    public async Task<ActionResult<UserResponse>> UpdateUser(
        Guid id,
        [FromBody] UpdateUserRequest body,
        CancellationToken cancellationToken)
    {
        var result = await users.UpdateAsync(
            id,
            new UserUpdate
            {
                DisplayName = body.DisplayName,
                Email = body.Email,
                AvatarUrl = body.AvatarUrl,
                Role = body.Role,
                IsActive = body.IsActive,
                RevokeSessions = body.RevokeSessions,
            },
            ActingUserId(),
            cancellationToken);

        if (result.Succeeded)
        {
            return Ok(UserResponseMapper.From(result.User!));
        }

        // 404 for a missing account, 409 for one that already holds the e-mail, and
        // 400 for the rest. The reason enum decides; the message never does.
        return result.Reason switch
        {
            UserUpdateFailureReason.NotFound => NotFound(),
            UserUpdateFailureReason.EmailTaken => Conflict(Problem(result.Error, "email-em-uso")),
            _ => BadRequest(Problem(result.Error, "atualizacao-invalida")),
        };
    }

    [HttpGet("audit")]
    [Authorize(Policy = Permissions.AuditRead)]
    public async Task<ActionResult<PagedResponse<AuditLogResponse>>> Audit(
        [FromQuery] Guid? userId,
        [FromQuery] string? action,
        [FromQuery] bool? onlyFailures,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var result = await users.ListAuditAsync(
            new AuditLogQuery
            {
                UserId = userId,
                Action = action,
                OnlyFailures = onlyFailures,
                From = from,
                To = to,
                Page = page,
                PageSize = pageSize,
            },
            cancellationToken);

        return Ok(new PagedResponse<AuditLogResponse>(
            [.. result.Items.Select(entry => new AuditLogResponse(
                entry.Id,
                entry.CreatedAt,
                entry.UserId,
                entry.UserName,
                entry.Action,
                entry.EntityType,
                entry.EntityId,
                entry.Success,
                entry.FailureReason,
                entry.IpAddress,
                entry.CorrelationId))],
            result.Total,
            result.Page,
            result.PageSize));
    }

    private Guid ActingUserId() => User.RequireUserId();

    private static ProblemDetails Problem(string? detail, string type) => new()
    {
        Detail = detail,
        Type = $"https://redenerd.example/problemas/{type}",
        Title = type,
    };
}
