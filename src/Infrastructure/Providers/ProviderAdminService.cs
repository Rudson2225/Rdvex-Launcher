using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Abstractions;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Application.Providers;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;
using RedeNerd.Infrastructure.Providers;

namespace RedeNerd.Infrastructure.Providers;

/// <summary>
/// The admin panel's view of providers: which exist, which are on, how they are
/// behaving, and which keys are configured.
///
/// A credential is stored and can be replaced or deleted, never read. <see cref="Map"/>
/// returns a fingerprint instead of a value even to a caller inside the API, so there
/// is exactly one way this data becomes an HTTP response and that way does not
/// include the secret.
/// </summary>
public sealed class ProviderAdminService(
    RedeNerdDbContext db,
    IModpackProviderRegistry registry,
    IProviderStateStore stateStore,
    ISecretProtector protector,
    IRequestContext requestContext,
    IClock clock,
    ILogger<ProviderAdminService> logger) : IProviderAdminService
{
    /// <summary>
    /// Every provider this deployment knows about, wired or not.
    ///
    /// The union of the registry and <c>provider_states</c>, deliberately. Listing
    /// only the registry would make an unwired provider invisible, and the operator's
    /// first question about an empty CurseForge tab — "is it off, or is it not
    /// there?" — would have no answer in the panel at all. Listing only the table
    /// would do the same from the other side, and would also mean a row could
    /// conjure a provider that no code implements. The union answers the question
    /// and separates the two cases: <c>IsConfigured</c> says which.
    /// </summary>
    public async Task<IReadOnlyList<ProviderStateView>> ListAsync(CancellationToken cancellationToken)
    {
        var states = await db.ProviderStates
            .AsNoTracking()
            .ToDictionaryAsync(p => p.ProviderId, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var known = states.Keys
            .Concat(registry.GetAll().Select(p => p.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var credentials = await LoadCredentialStatusesAsync(known, cancellationToken);
        var health = await registry.GetHealthAsync(cancellationToken);
        var healthById = health.ToDictionary(h => h.ProviderId, StringComparer.OrdinalIgnoreCase);

        return
        [
            .. known
                .Select(id => states.TryGetValue(id, out var state) ? state : MissingState(id))
                .OrderBy(s => s.SortOrder)
                .ThenBy(s => s.ProviderId, StringComparer.OrdinalIgnoreCase)
                .Select(state => Map(state, registry, stateStore, credentials, healthById)),
        ];
    }

    /// <summary>A provider the deployment knows by id but has no row for yet.</summary>
    private static ProviderStateEntity MissingState(string providerId) => new()
    {
        ProviderId = providerId,
        DisplayName = providerId,
        IsEnabled = true,
    };

    public async Task<ProviderStateView?> GetAsync(string providerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        var state = await db.ProviderStates
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProviderId == providerId, cancellationToken);

        if (state is null && !registry.TryGet(providerId, out _))
        {
            return null;
        }

        state ??= MissingState(providerId);

        var credentials = await LoadCredentialStatusesAsync([providerId], cancellationToken);
        var health = await registry.ProbeAsync(providerId, cancellationToken);

        return Map(state, registry, stateStore, credentials, new Dictionary<string, ProviderHealth>(StringComparer.OrdinalIgnoreCase)
        {
            [providerId] = health,
        });
    }

    public async Task<ProviderStateView?> SetEnabledAsync(
        string providerId,
        bool enabled,
        Guid actingUserId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        // A provider this deployment has neither wired nor a row for is a 404. A row
        // alone is enough to toggle: the table is how the deployment records which
        // sources it intends to run, and refusing to switch one off would leave an
        // operator with a provider they cannot silence.
        if (!registry.TryGet(providerId, out _) &&
            !await db.ProviderStates.AnyAsync(p => p.ProviderId == providerId, cancellationToken))
        {
            return null;
        }

        await stateStore.SetEnabledAsync(providerId, enabled, actingUserId, cancellationToken);

        await WriteAuditAsync(
            actingUserId,
            enabled ? "admin.provider_enable" : "admin.provider_disable",
            providerId,
            detail: null,
            cancellationToken);

        ProviderAdminLog.ProviderToggled(logger, providerId, enabled, actingUserId);

        return await GetAsync(providerId, cancellationToken);
    }

    public async Task<ProviderCredentialStatus> StoreCredentialAsync(
        string providerId,
        string label,
        string apiKey,
        Guid actingUserId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        // The key is trimmed of surrounding whitespace because operators paste it out
        // of a web page, and a trailing newline would turn every call into a 401 with
        // nothing in the logs to explain it.
        var trimmed = apiKey.Trim();

        var state = await db.ProviderStates.FirstOrDefaultAsync(p => p.ProviderId == providerId, cancellationToken);
        if (state is null)
        {
            state = new ProviderStateEntity
            {
                ProviderId = providerId,
                DisplayName = providerId,
                SortOrder = 0,
            };

            db.ProviderStates.Add(state);
        }

        var existing = await db.ProviderCredentials
            .FirstOrDefaultAsync(c => c.ProviderId == providerId && c.Label == label, cancellationToken);

        if (existing is null)
        {
            existing = new ProviderCredentialEntity
            {
                Id = Guid.NewGuid(),
                ProviderId = providerId,
                Label = label,
                ProtectedValue = string.Empty,
            };

            db.ProviderCredentials.Add(existing);
        }

        // Encrypt before anything else touches the value: from here on the entity
        // holds ciphertext, and the plaintext lives only in this stack frame.
        existing.ProtectedValue = protector.Protect(trimmed);
        existing.IsActive = true;
        existing.CreatedAt = clock.UtcNow;
        existing.CreatedByUserId = actingUserId;

        await db.SaveChangesAsync(cancellationToken);

        var fingerprint = protector.Fingerprint(trimmed);

        // The fingerprint and the id are logged; the value is not, and there is no
        // overload of this call that could log it.
        ProviderAdminLog.CredentialStored(logger, providerId, label, fingerprint, actingUserId);

        await WriteAuditAsync(
            actingUserId,
            "admin.provider_credential_set",
            providerId,
            // The label and fingerprint are safe to record: they identify *which*
            // key changed without disclosing it. A trail that could not answer
            // "was the new key stored?" would be no trail at all.
            detail: $"label={label}; fingerprint={fingerprint}",
            cancellationToken);

        return Map(existing, fingerprint);
    }

    public async Task<bool> DeleteCredentialAsync(
        string providerId,
        Guid credentialId,
        Guid actingUserId,
        CancellationToken cancellationToken)
    {
        var credential = await db.ProviderCredentials
            .FirstOrDefaultAsync(c => c.Id == credentialId && c.ProviderId == providerId, cancellationToken);

        if (credential is null)
        {
            return false;
        }

        db.ProviderCredentials.Remove(credential);
        await db.SaveChangesAsync(cancellationToken);

        await WriteAuditAsync(
            actingUserId,
            "admin.provider_credential_delete",
            providerId,
            detail: $"label={credential.Label}",
            cancellationToken);

        ProviderAdminLog.CredentialDeleted(logger, providerId, label: credential.Label);

        return true;
    }

    /// <summary>
    /// Appends to the audit log in the same shape the user panel uses: the actor,
    /// not just the target, because "the provider was disabled" without "by whom"
    /// answers no question worth asking.
    /// </summary>
    private async Task WriteAuditAsync(
        Guid actingUserId,
        string action,
        string entityId,
        string? detail,
        CancellationToken cancellationToken)
    {
        var actorName = await db.Users
            .Where(u => u.Id == actingUserId)
            .Select(u => u.UserName)
            .FirstOrDefaultAsync(cancellationToken);

        db.AuditLogs.Add(new AuditLogEntity
        {
            CreatedAt = clock.UtcNow,
            UserId = actingUserId,
            UserName = actorName,
            Action = action,
            EntityType = nameof(ProviderStateEntity),
            EntityId = entityId,
            Detail = detail,
            Success = true,
            FailureReason = null,
            IpAddress = requestContext.IpAddress,
            UserAgent = requestContext.UserAgent,
            CorrelationId = requestContext.CorrelationId,
        });

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Dictionary<string, IReadOnlyList<ProviderCredentialStatus>>> LoadCredentialStatusesAsync(
        IEnumerable<string> providerIds,
        CancellationToken cancellationToken)
    {
        var ids = providerIds.ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<string, IReadOnlyList<ProviderCredentialStatus>>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await db.ProviderCredentials
            .AsNoTracking()
            .Where(c => ids.Contains(c.ProviderId))
            .OrderBy(c => c.Label)
            .ToListAsync(cancellationToken);

        var result = new Dictionary<string, IReadOnlyList<ProviderCredentialStatus>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in rows.GroupBy(c => c.ProviderId, StringComparer.OrdinalIgnoreCase))
        {
            // The fingerprint is recomputed from the decrypted value rather than
            // stored: a fingerprint is not a secret, but deriving it on read means
            // there is no second copy of anything derived from the key at rest.
            IReadOnlyList<ProviderCredentialStatus> statuses =
            [
                .. group.Select(c => Map(c, protector.Fingerprint(protector.Unprotect(c.ProtectedValue)))),
            ];

            result[group.Key] = statuses;
        }

        return result;
    }

    private static ProviderStateView Map(
        ProviderStateEntity state,
        IModpackProviderRegistry registry,
        IProviderStateStore stateStore,
        Dictionary<string, IReadOnlyList<ProviderCredentialStatus>> credentials,
        IReadOnlyDictionary<string, ProviderHealth> health)
    {
        var known = registry.TryGet(state.ProviderId, out var provider);

        return new ProviderStateView
        {
            ProviderId = state.ProviderId,
            // A state row may carry a stale display name from a build that configured
            // the provider differently; the live provider is the better answer.
            DisplayName = provider?.DisplayName ?? state.DisplayName,
            IsEnabled = stateStore.IsEnabled(state.ProviderId) && state.IsEnabled,
            // "Configured" means the deployment has what the provider needs to work:
            // - Network: nothing external, always configured.
            // - CurseForge/etc.: need a stored API key.
            IsConfigured = known && (provider?.Id == "network" ||
                                     credentials.ContainsKey(state.ProviderId) &&
                                     credentials[state.ProviderId].Count > 0),
            SortOrder = state.SortOrder,
            UpdatedAt = state.UpdatedAt,
            UpdatedByUserId = state.UpdatedByUserId,
            Capabilities = provider?.Capabilities ?? ProviderCapabilities.None,
            Health = health.GetValueOrDefault(state.ProviderId),
            Credentials = credentials.GetValueOrDefault(state.ProviderId) ?? [],
        };
    }

    private static ProviderCredentialStatus Map(ProviderCredentialEntity entity, string fingerprint) => new()
    {
        ProviderId = entity.ProviderId,
        Label = entity.Label,
        Fingerprint = fingerprint,
        IsActive = entity.IsActive,
        CreatedAt = entity.CreatedAt,
        LastUsedAt = entity.LastUsedAt,
        CreatedByUserId = entity.CreatedByUserId,
    };
}

internal static partial class ProviderAdminLog
{
    [LoggerMessage(LogLevel.Information, "Provider {ProviderId} alternado para {Enabled} por {ActorId}.")]
    public static partial void ProviderToggled(ILogger logger, string providerId, bool enabled, Guid actorId);

    [LoggerMessage(
        LogLevel.Information,
        "Credencial {Label} do provider {ProviderId} definida (fingerprint {Fingerprint}) por {ActorId}.")]
    public static partial void CredentialStored(ILogger logger, string providerId, string label, string fingerprint, Guid actorId);

    [LoggerMessage(LogLevel.Information, "Credencial {Label} do provider {ProviderId} removida.")]
    public static partial void CredentialDeleted(ILogger logger, string providerId, string label);
}
