using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Api.Contracts;

/// <summary>
/// Projects a provider to its wire shape.
///
/// The mapping is where the API-key boundary is enforced: <see cref="ProviderStateView"/>
/// never carries a key, and this mapper has no path by which one could appear even if
/// a future change put one in the view — the response record simply has nowhere to put
/// it. A credential arrives as a label and a fingerprint, which is enough to tell two
/// keys apart and not enough to use either.
/// </summary>
public static class ProviderResponseMapper
{
    public static ProviderResponse From(ProviderStateView view) => new(
        view.ProviderId,
        view.DisplayName,
        view.IsEnabled,
        view.IsConfigured,
        view.SortOrder,
        view.UpdatedAt,
        Capabilities(view.Capabilities),
        view.Health is null ? null : Health(view.Health),
        [.. view.Credentials.Select(Credential)]);

    public static ProviderResponse From(ProviderHealth health) => new(
        health.ProviderId,
        health.DisplayName,
        health.Enabled,
        IsConfigured: true,
        SortOrder: 0,
        UpdatedAt: null,
        Capabilities(health.Capabilities),
        Health(health),
        []);

    private static ProviderCredentialResponse Credential(ProviderCredentialStatus status) => new(
        Id: null,
        status.Label,
        status.Fingerprint,
        status.IsActive,
        status.CreatedAt,
        status.LastUsedAt);

    private static ProviderCapabilitiesResponse Capabilities(ProviderCapabilities capabilities) => new(
        Search: capabilities.HasFlag(ProviderCapabilities.Search),
        Versions: capabilities.HasFlag(ProviderCapabilities.Versions),
        Dependencies: capabilities.HasFlag(ProviderCapabilities.Dependencies),
        DirectDownloadUrls: capabilities.HasFlag(ProviderCapabilities.DirectDownloadUrls),
        AuthoritativeHashes: capabilities.HasFlag(ProviderCapabilities.AuthoritativeHashes),
        SignedManifests: capabilities.HasFlag(ProviderCapabilities.SignedManifests),
        RateLimitHeaders: capabilities.HasFlag(ProviderCapabilities.RateLimitHeaders),
        Pagination: capabilities.HasFlag(ProviderCapabilities.Pagination));

    private static ProviderHealthResponse Health(ProviderHealth health) => new(
        health.ProviderId,
        IsHealthy: health.Status == ProviderHealthStatus.Healthy,
        LastLatencyMs: health.Latency?.TotalMilliseconds,
        health.ConsecutiveFailures,
        health.LastCheckedAt,
        health.Message);
}
