namespace RedeNerd.Api.Contracts;

public sealed record ProviderCapabilitiesResponse(
    bool Search,
    bool Versions,
    bool Dependencies,
    bool DirectDownloadUrls,
    bool AuthoritativeHashes,
    bool SignedManifests,
    bool RateLimitHeaders,
    bool Pagination);

public sealed record ProviderHealthResponse(
    string ProviderId,
    bool IsHealthy,
    double? LastLatencyMs,
    int ConsecutiveFailures,
    DateTimeOffset? LastCheckedAt,
    string? LastError);

public sealed record ProviderCredentialResponse(
    Guid? Id,
    string Label,
    string Fingerprint,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt);

public sealed record ProviderResponse(
    string ProviderId,
    string? DisplayName,
    bool IsEnabled,
    bool IsConfigured,
    int SortOrder,
    DateTimeOffset? UpdatedAt,
    ProviderCapabilitiesResponse Capabilities,
    ProviderHealthResponse? Health,
    IReadOnlyList<ProviderCredentialResponse> Credentials);

public sealed record SetProviderEnabledRequest(bool IsEnabled);

public sealed record SetProviderCredentialRequest(string Label, string ApiKey);
