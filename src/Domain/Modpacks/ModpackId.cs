using System.Diagnostics.CodeAnalysis;

namespace RedeNerd.Domain.Modpacks;

/// <summary>
/// A provider-scoped identity. Two projects that happen to share a numeric id
/// (and every provider has numeric ids) are never the same project, so the
/// provider is part of the identity, not decoration on it.
///
/// <see cref="Source"/> alone is not enough to be an identity. It is a closed
/// enum, so every provider this build has never heard of lands on
/// <see cref="ModpackSource.Other"/> — and two different third-party providers
/// both minting project "1" would then share a cache key, so a cached search
/// result from one would be served as the other. <see cref="ProviderId"/> carries
/// the concrete provider id, which keeps the key unique for providers that are
/// unknown to this build without making the enum open-ended.
/// </summary>
public readonly record struct ModpackId
{
    private ModpackId(ModpackSource source, string providerId, string externalId)
    {
        Source = source;
        ProviderId = providerId;
        ExternalId = externalId;
    }

    public ModpackSource Source { get; }

    /// <summary>
    /// Configuration id of the provider that produced this identity, e.g. "curseforge"
    /// or "ftb". Equal to <see cref="Source"/>'s API string for known sources.
    /// </summary>
    public string ProviderId { get; }

    /// <summary>The provider's own identifier, used verbatim in provider calls.</summary>
    public string ExternalId { get; }

    public bool IsEmpty => Source == ModpackSource.Unknown || string.IsNullOrEmpty(ExternalId);

    public static ModpackId Create(ModpackSource source, string externalId) =>
        Create(source, externalId, providerId: null);

    /// <summary>
    /// Builds an identity. Pass <paramref name="providerId"/> for a provider outside
    /// the built-in set; omitting it for <see cref="ModpackSource.Other"/> would
    /// collapse every such provider onto the same key.
    /// </summary>
    public static ModpackId Create(ModpackSource source, string externalId, string? providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);

        var resolvedProviderId = NormalizeProviderId(source, providerId);
        if (source == ModpackSource.Other && string.IsNullOrWhiteSpace(providerId))
        {
            throw new ArgumentException(
                "Uma fonte fora do conjunto conhecido precisa do id do provider: sem ele, dois providers distintos colidiriam na mesma identidade.",
                nameof(providerId));
        }

        return new ModpackId(source, resolvedProviderId, externalId.Trim());
    }

    public static bool TryCreate(string? source, string? externalId, [NotNullWhen(true)] out ModpackId id) =>
        TryCreate(source, providerId: null, externalId, out id);

    public static bool TryCreate(string? source, string? providerId, string? externalId, [NotNullWhen(true)] out ModpackId id)
    {
        id = default;
        if (string.IsNullOrWhiteSpace(externalId))
        {
            return false;
        }

        var parsed = ModpackSources.Parse(source);
        if (parsed == ModpackSource.Other && string.IsNullOrWhiteSpace(providerId))
        {
            return false;
        }

        id = new ModpackId(parsed, NormalizeProviderId(parsed, providerId), externalId.Trim());
        return true;
    }

    public override string ToString() => $"{ProviderId}:{ExternalId}";

    /// <summary>
    /// Stable key for caches, dictionary lookups and dedupe. Deliberately not the
    /// display name, which is mutable and not unique.
    /// </summary>
    public string CacheKey => ToString();

    private static string NormalizeProviderId(ModpackSource source, string? providerId)
    {
        if (source == ModpackSource.Unknown)
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(providerId))
        {
            return providerId.Trim().ToLowerInvariant();
        }

        return source.ToApiString();
    }
}
