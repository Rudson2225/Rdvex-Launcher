using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RedeNerd.Api.Contracts;
using RedeNerd.Api.Infrastructure;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Authorization;

namespace RedeNerd.Api.Controllers;

/// <summary>
/// Reading and administering provider sources.
///
/// Every action names a permission, never a role, for the reason the rest of the
/// admin surface does: these routes are the ones that decide where a user's
/// modpacks come from and which third party holds a key for this deployment.
///
/// There is deliberately no "read the key" action. <c>providers.write</c> can set
/// and delete a key; nothing can read one back, because a permission that returns a
/// secret turns every admin session into a target.
/// </summary>
[ApiController]
[Route("api/providers")]
[Authorize(Policy = AuthorizationPolicies.Staff)]
public sealed class ProvidersController(IProviderAdminService providers) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.ProvidersRead)]
    public async Task<ActionResult<IReadOnlyList<ProviderResponse>>> List(CancellationToken cancellationToken)
    {
        var views = await providers.ListAsync(cancellationToken);
        IReadOnlyList<ProviderResponse> response = [.. views.Select(ProviderResponseMapper.From)];
        return Ok(response);
    }

    [HttpGet("{providerId}")]
    [Authorize(Policy = Permissions.ProvidersRead)]
    public async Task<ActionResult<ProviderResponse>> Get(string providerId, CancellationToken cancellationToken)
    {
        var provider = await providers.GetAsync(providerId, cancellationToken);
        return provider is null ? NotFound() : Ok(ProviderResponseMapper.From(provider));
    }

    [HttpPost("{providerId}/enabled")]
    [Authorize(Policy = Permissions.ProvidersWrite)]
    public async Task<ActionResult<ProviderResponse>> SetEnabled(
        string providerId,
        [FromBody] SetProviderEnabledRequest body,
        CancellationToken cancellationToken)
    {
        var provider = await providers.SetEnabledAsync(
            providerId,
            body.IsEnabled,
            User.RequireUserId(),
            cancellationToken);

        // 404 rather than 400: a provider this build was not configured with is a
        // wrong URL, and turning on a provider that does not exist is not a
        // validation failure the caller can fix by editing the boolean.
        return provider is null ? NotFound() : Ok(ProviderResponseMapper.From(provider));
    }

    [HttpPost("{providerId}/credentials")]
    [Authorize(Policy = Permissions.ProvidersWrite)]
    public async Task<ActionResult<ProviderCredentialResponse>> StoreCredential(
        string providerId,
        [FromBody] SetProviderCredentialRequest body,
        CancellationToken cancellationToken)
    {
        var status = await providers.StoreCredentialAsync(
            providerId,
            body.Label,
            body.ApiKey,
            User.RequireUserId(),
            cancellationToken);

        // 201 with a fingerprint, never the key: the caller gets confirmation that
        // the value was stored and an opaque handle to compare against, which is
        // the whole point of a write-only field.
        return Created(
            $"/api/providers/{providerId}/credentials/{status.Label}",
            new ProviderCredentialResponse(
                Id: null,
                status.Label,
                status.Fingerprint,
                status.IsActive,
                status.CreatedAt,
                status.LastUsedAt));
    }

    [HttpDelete("{providerId}/credentials/{credentialId:guid}")]
    [Authorize(Policy = Permissions.ProvidersWrite)]
    public async Task<IActionResult> DeleteCredential(
        string providerId,
        Guid credentialId,
        CancellationToken cancellationToken)
    {
        var deleted = await providers.DeleteCredentialAsync(
            providerId,
            credentialId,
            User.RequireUserId(),
            cancellationToken);

        return deleted ? NoContent() : NotFound();
    }
}
