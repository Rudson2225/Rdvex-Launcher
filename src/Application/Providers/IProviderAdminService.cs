using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Providers;

/// <summary>
/// A provider's stored API key, as far as anything outside the secret store is
/// allowed to know about it.
///
/// The value itself is never in this record, and no endpoint ever returns it: an
/// admin can set a key and can see that one is configured, but cannot read it back
/// out. A compromised admin account can overwrite a provider key — which is
/// auditable and reversible — but cannot exfiltrate it and hand it to someone else.
/// </summary>
public sealed record ProviderCredentialStatus
{
    public required string ProviderId { get; init; }

    public required string Label { get; init; }

    /// <summary>Non-reversible proof a key exists, e.g. <c>sha256:ab12cd34…</c>.</summary>
    public required string Fingerprint { get; init; }

    public bool IsActive { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? LastUsedAt { get; init; }

    public Guid? CreatedByUserId { get; init; }
}

public sealed record ProviderStateView
{
    public required string ProviderId { get; init; }

    public string? DisplayName { get; init; }

    public bool IsEnabled { get; init; }

    /// <summary>False when the deployment's configuration never asked for this provider.</summary>
    public bool IsConfigured { get; init; }

    public int SortOrder { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public Guid? UpdatedByUserId { get; init; }

    public ProviderCapabilities Capabilities { get; init; }

    public ProviderHealth? Health { get; init; }

    public IReadOnlyList<ProviderCredentialStatus> Credentials { get; init; } = [];
}

/// <summary>
/// Reads a provider's key for use in a server-side call, and nothing else.
///
/// The launcher never sees this interface. CurseForge file URLs are minted here and
/// handed on as a <see cref="DownloadPlan"/>, so the key that authorises them stays
/// on the server (ARCHITECTURE.md §3.3).
/// </summary>
public interface IProviderCredentialReader
{
    /// <summary>
    /// The active key for a provider, or <c>null</c> when none is stored.
    ///
    /// Returns the value; callers must not log it, cache it beyond the call, or
    /// include it in an error message.
    /// </summary>
    Task<string?> GetApiKeyAsync(string providerId, CancellationToken cancellationToken = default);
}

/// <summary>What the admin panel can do about providers, and read about them.</summary>
public interface IProviderAdminService
{
    Task<IReadOnlyList<ProviderStateView>> ListAsync(CancellationToken cancellationToken);

    Task<ProviderStateView?> GetAsync(string providerId, CancellationToken cancellationToken);

    /// <summary>Turns a provider on or off. The toggle is durable before this returns.</summary>
    Task<ProviderStateView?> SetEnabledAsync(
        string providerId,
        bool enabled,
        Guid actingUserId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stores a provider key, replacing any previous one for the same label.
    ///
    /// The value is written encrypted and is not readable afterwards, by anyone,
    /// including this service: it is a write-only field by design.
    /// </summary>
    Task<ProviderCredentialStatus> StoreCredentialAsync(
        string providerId,
        string label,
        string apiKey,
        Guid actingUserId,
        CancellationToken cancellationToken);

    /// <summary>Removes a stored key. Used to rotate a compromised key.</summary>
    Task<bool> DeleteCredentialAsync(
        string providerId,
        Guid credentialId,
        Guid actingUserId,
        CancellationToken cancellationToken);
}

public static class ProviderAdminFailures
{
    public const string ProviderNotConfigured = "provider-nao-configurado";
    public const string ProviderUnknown = "provider-desconhecido";
    public const string CredentialNotFound = "credencial-nao-encontrada";
    public const string KeyRejected = "chave-rejeitada";
}
