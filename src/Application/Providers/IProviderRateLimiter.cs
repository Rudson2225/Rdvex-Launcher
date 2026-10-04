using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Providers;

/// <summary>
/// The limiter's input for one provider: its identifier and the allowance to enforce.
/// </summary>
/// <remarks>
/// A distinct type rather than a live <see cref="IModpackProvider"/> on purpose. The
/// limiter needs a provider's <see cref="ProviderRateLimit"/> to size a bucket, and a
/// provider needs the limiter to send a request — wiring the limiter to the providers
/// themselves makes that a cycle, and the container resolves it by throwing at the
/// first search. Policies carry the same three numbers without the cycle.
/// </remarks>
public sealed record ProviderRateLimitPolicy
{
    public required string ProviderId { get; init; }

    public required int RequestsPerMinute { get; init; }

    public required int BurstCapacity { get; init; }
}

/// <summary>What the limiter currently believes about one provider's allowance.</summary>
public sealed record ProviderRateLimitSnapshot
{
    public required string ProviderId { get; init; }

    public required int RequestsPerMinute { get; init; }

    public required int BurstCapacity { get; init; }

    /// <summary>Tokens available right now, including the partial refill.</summary>
    public required double AvailableTokens { get; init; }

    /// <summary>Set while the provider has told us to back off, from its own Retry-After.</summary>
    public DateTimeOffset? ThrottledUntil { get; init; }

    /// <summary>What the provider's own quota headers last reported, when it reports them.</summary>
    public int? ServerReportedRemaining { get; init; }

    public bool IsThrottled => ThrottledUntil is not null;

    public TimeSpan? RetryAfter(DateTimeOffset now) =>
        ThrottledUntil is { } until && until > now ? until - now : null;
}

/// <summary>
/// Per-provider request pacing (ARCHITECTURE.md §3.5).
///
/// Each provider publishes its own policy in <see cref="ProviderRateLimit"/> and this
/// paces every call to it, so the limit is enforced per provider and not once for the
/// whole application — a user searching Nossa Rede and CurseForge at the same time
/// draws from two unrelated budgets and exhausting one must not throttle the other.
/// </summary>
public interface IProviderRateLimiter
{
    /// <summary>
    /// Waits until a request may be made, then consumes one token.
    ///
    /// Waits rather than throwing: pacing is the difference between a slow provider and
    /// a dead one, and the caller cannot do anything useful in the gap. A caller with a
    /// deadline passes a cancellation token and gets cancelled out of the wait, which
    /// the executor turns into its own timeout handling.
    /// </summary>
    Task WaitForSlotAsync(string providerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that the provider asked us to stop, and for how long.
    ///
    /// Called from the HTTP layer when a 429 arrives. The value is the provider's own
    /// <c>Retry-After</c> when it sent one, because a limiter that invents its own idea
    /// of how long to wait is how a client ends up banned for not believing the server.
    /// </summary>
    void OnThrottled(string providerId, TimeSpan retryAfter);

    /// <summary>
    /// Adopts the provider's own remaining-allowance header, when it publishes one.
    ///
    /// This exists so the local bucket converges on the server's accounting instead of
    /// drifting from it: after a burst of requests the local bucket may believe it has
    /// capacity the provider has already withdrawn, and the result is a burst of 429s
    /// that look, from our side, like random failure.
    /// </summary>
    void OnQuotaObserved(string providerId, int remaining, TimeSpan? resetAfter);

    ProviderRateLimitSnapshot GetSnapshot(string providerId);

    IReadOnlyList<ProviderRateLimitSnapshot> GetSnapshots();
}
