using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.Providers.RateLimiting;

/// <summary>
/// The allowance this client holds itself to for each provider, in one place.
/// </summary>
/// <remarks>
/// The numbers are documented facts about somebody else's service, not tuning knobs of
/// ours: CurseForge documents 40 requests/second on its standard tier, and the network
/// provider is our own database, so it gets a ceiling high enough to serve a search page
/// and low enough to stop one request from fanning out into an unbounded pile of queries.
///
/// Keeping them here — rather than inline in each adapter — is what lets the limiter and
/// the providers agree. The limiter cannot ask a provider for its policy: a provider
/// needs the limiter to send a request, and that pairing is a dependency cycle. Both
/// sides therefore read the same record, which is why a change to a limit is a change in
/// exactly one file.
///
/// Header names are part of the same fact — they are how the client reads the provider's
/// own accounting — so they travel with the numbers rather than being restated per
/// adapter where a typo would simply disable the correction silently.
/// </remarks>
public static class ProviderRateLimits
{
    /// <summary>CurseForge: 40/second on the standard tier, which is 2400/minute.</summary>
    public static ProviderRateLimit CurseForge { get; } = new()
    {
        RequestsPerMinute = 2400,
        BurstCapacity = 40,
        RetryAfterHeader = "Retry-After",
        RequestsRemainingHeader = "x-ratelimit-remaining",
        RequestsLimitHeader = "x-ratelimit-limit",
    };

    /// <summary>
    /// Our own catalogue. Paced like any other provider so that the aggregate search
    /// cannot turn into an unbounded pile of queries against the instance the community
    /// is paying for.
    /// </summary>
    public static ProviderRateLimit Network { get; } = new()
    {
        RequestsPerMinute = 600,
        BurstCapacity = 100,
    };

    /// <summary>Every known provider's policy, for the limiter's constructor.</summary>
    public static IReadOnlyList<ProviderRateLimitPolicy> All { get; } =
    [
        Policy(ModpackSources.NetworkId, Network),
        Policy(ModpackSources.CurseForgeId, CurseForge),
    ];

    public static ProviderRateLimitPolicy Policy(string providerId, ProviderRateLimit limit) => new()
    {
        ProviderId = providerId,
        RequestsPerMinute = limit.RequestsPerMinute,
        BurstCapacity = limit.BurstCapacity,
    };
}
