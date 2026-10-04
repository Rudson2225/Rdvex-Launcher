using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RedeNerd.Api.Contracts;
using RedeNerd.Api.Infrastructure;
using RedeNerd.Application.Users;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Authorization;
using ApiUserResponse = RedeNerd.Api.Contracts.UserResponse;

namespace RedeNerd.Api.Controllers;

/// <summary>
/// Accounts, as the launcher and the admin panel see them.
///
/// Two surfaces with two different postures, and the difference is enforced by the
/// policy on each action rather than by a check inside a method: a player may read
/// and edit their own account and nothing else, while reading the whole list needs
/// <c>users.read</c> and editing anyone needs <c>users.write</c> (§11 control 18).
/// </summary>
[ApiController]
[Route("api/users")]
[Authorize(Policy = AuthorizationPolicies.Authenticated)]
public sealed class UsersController(IUserAdminService users) : ControllerBase
{
    /// <summary>The signed-in account, with its permissions. The launcher's first call.</summary>
    [HttpGet("me")]
    public async Task<ActionResult<ApiUserResponse>> Me(CancellationToken cancellationToken) =>
        Ok(UserResponseMapper.From(await GetSelfAsync(cancellationToken)));

    /// <summary>
    /// Edit your own display name, avatar and e-mail. There is no role and no
    /// active flag here on purpose: self-service is how a privilege-escalation bug
    /// starts.
    /// </summary>
    [HttpPut("me")]
    public async Task<ActionResult<ApiUserResponse>> UpdateSelf(
        [FromBody] UpdateSelfRequest body,
        CancellationToken cancellationToken)
    {
        var self = await GetSelfAsync(cancellationToken);

        var result = await users.UpdateAsync(
            self.Id,
            new UserUpdate { DisplayName = body.DisplayName, Email = body.Email, AvatarUrl = body.AvatarUrl },
            self.Id,
            cancellationToken);

        if (!result.Succeeded)
        {
            return BadRequest(Problem(result.Error, "perfil-invalido"));
        }

        return Ok(UserResponseMapper.From(result.User!));
    }

    [HttpGet]
    [Authorize(Policy = Permissions.UsersRead)]
    public async Task<ActionResult<PagedResponse<ApiUserResponse>>> List(
        [FromQuery] string? search,
        [FromQuery] RoleName? role,
        [FromQuery] bool? requiresTwoFactor,
        [FromQuery] bool includeInactive = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var result = await users.ListAsync(
            new UserQuery
            {
                Search = search,
                Role = role,
                RequiresTwoFactor = requiresTwoFactor,
                IncludeInactive = includeInactive,
                Page = page,
                PageSize = pageSize,
            },
            cancellationToken);

        return Ok(new PagedResponse<ApiUserResponse>(
            [.. result.Items.Select(UserResponseMapper.From)],
            result.Total,
            result.Page,
            result.PageSize));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.UsersRead)]
    public async Task<ActionResult<ApiUserResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var user = await users.GetAsync(id, cancellationToken);

        return user is null
            ? NotFound()
            : Ok(UserResponseMapper.From(user));
    }

    private async Task<Domain.Identity.User> GetSelfAsync(CancellationToken cancellationToken)
    {
        var id = User.RequireUserId();

        return await users.GetAsync(id, cancellationToken)
            ?? throw new InvalidOperationException("A conta do token não existe mais.");
    }

    private static ProblemDetails Problem(string? detail, string type) => new()
    {
        Detail = detail,
        Type = $"https://redenerd.example/problemas/{type}",
        Title = type,
    };
}
