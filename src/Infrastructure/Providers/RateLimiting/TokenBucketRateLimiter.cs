using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.Providers.RateLimiting;

/// <summary>
/// A token bucket per provider, refilled continuously at the provider's own published
/// rate (ARCHITECTURE.md §3.5).
///
/// A bucket rather than a fixed window because a fixed window has a property no rate
/// limit wants: every client that failed at the end of one window retries at the start
/// of the next, so the provider sees two bursts the size of the limit where it allowed
/// for one continuous trickle. Buckets let a spent budget refill smoothly, which is
/// what keeps a search that fans out to three providers from arriving at one of them
/// as a thundering herd.
///
/// Each provider gets its own bucket and its own policy. Nothing is shared between
/// providers: a CurseForge budget has nothing to do with the catalogue's, and one
/// provider being throttled must never slow another down.
/// </summary>
public sealed class TokenBucketRateLimiter : IProviderRateLimiter
{
    private readonly Dictionary<string, Bucket> buckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, ProviderRateLimit> policies;
    private readonly IClock clock;
    private readonly ILogger<TokenBucketRateLimiter> logger;
    private readonly Lock gate = new();

    public TokenBucketRateLimiter(
        IEnumerable<ProviderRateLimitPolicy> policies,
        IClock clock,
        ILogger<TokenBucketRateLimiter> logger)
    {
        this.clock = clock;
        this.logger = logger;

        // Snapshotted at construction: the policy is a configuration value, and reading
        // it per call would mean walking the provider list on the request path for a
        // number that changes only on redeploy.
        this.policies = policies.ToDictionary(
            p => p.ProviderId,
            p => new ProviderRateLimit { RequestsPerMinute = p.RequestsPerMinute, BurstCapacity = p.BurstCapacity },
            StringComparer.OrdinalIgnoreCase);
    }

    public TokenBucketRateLimiter(IEnumerable<ProviderRateLimitPolicy> policies, IClock clock)
        : this(policies, clock, NullLogger<TokenBucketRateLimiter>.Instance)
    {
    }

    public async Task WaitForSlotAsync(string providerId, CancellationToken cancellationToken = default)
    {
        var wait = Reserve(providerId);
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        Log.Waiting(logger, providerId, wait.TotalMilliseconds);
        await Task.Delay(wait, clock.TimeProvider, cancellationToken).ConfigureAwait(false);
    }

    public void OnThrottled(string providerId, TimeSpan retryAfter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        // The provider's own Retry-After is authoritative. A floor of one second is
        // applied because some providers send `Retry-After: 0` on a soft throttle, and
        // honouring that literally would mean retrying instantly against a server that
        // just told us to stop — the one behaviour the whole mechanism exists to avoid.
        var pause = retryAfter < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : retryAfter;
        var until = clock.UtcNow + pause;

        lock (gate)
        {
            var bucket = GetOrAdd(providerId);
            bucket.ThrottledUntil = until > bucket.ThrottledUntil ? until : bucket.ThrottledUntil;

            // Draining the bucket as well as pausing it: the server's budget is spent,
            // so a full local bucket would let the next request out immediately and
            // earn another 429 instead of honouring the pause we were just given.
            bucket.Tokens = 0;
        }

        Log.Throttled(logger, providerId, pause.TotalSeconds);
    }

    public void OnQuotaObserved(string providerId, int remaining, TimeSpan? resetAfter)
    {
        lock (gate)
        {
            var bucket = GetOrAdd(providerId);

            // The server's count wins over a locally optimistic one, and never the
            // other way round: a local bucket that believed it had more than the server
            // does is exactly the drift this method exists to correct.
            if (remaining < bucket.Tokens)
            {
                bucket.Tokens = remaining;
            }

            bucket.ServerRemaining = remaining;

            if (resetAfter is { } reset)
            {
                bucket.ServerResetAt = clock.UtcNow + reset;
            }
        }
    }

    public ProviderRateLimitSnapshot GetSnapshot(string providerId)
    {
        lock (gate)
        {
            var bucket = GetOrAdd(providerId);
            Refill(bucket);

            return Snapshot(bucket);
        }
    }

    public IReadOnlyList<ProviderRateLimitSnapshot> GetSnapshots()
    {
        lock (gate)
        {
            return [.. buckets.Values.Select(bucket =>
            {
                Refill(bucket);
                return Snapshot(bucket);
            })];
        }
    }

    /// <summary>
    /// Waits out any pause, then takes a token or reports how long until one exists.
    ///
    /// The wait is returned rather than awaited so that many callers can line up behind
    /// one refill instead of each sleeping a full window and arriving together.
    /// </summary>
    private TimeSpan Reserve(string providerId)
    {
        lock (gate)
        {
            var bucket = GetOrAdd(providerId);
            Refill(bucket);

            var now = clock.UtcNow;

            if (bucket.ThrottledUntil > now)
            {
                return bucket.ThrottledUntil - now;
            }

            // The pause has elapsed. If the server told us when its window resets and
            // that moment has not come, the budget is still empty — the reset header is
            // the provider's accounting, and a client that ignores it is one that gets
            // rate limited again immediately.
            if (bucket.ServerResetAt is { } resetAt && resetAt > now && bucket.Tokens <= 0)
            {
                return resetAt - now;
            }

            if (bucket.Tokens >= 1d)
            {
                bucket.Tokens -= 1d;
                return TimeSpan.Zero;
            }

            var deficit = 1d - bucket.Tokens;
            var delay = TimeSpan.FromSeconds(deficit / bucket.RefillPerSecond);

            // A token is reserved optimistically: the sleep is the reservation. Without
            // it, N callers all find the bucket under one token, all wait, and all leave
            // together — reintroducing the burst the bucket exists to prevent.
            bucket.Tokens = 0d;

            return delay;
        }
    }

    private Bucket GetOrAdd(string providerId)
    {
        if (buckets.TryGetValue(providerId, out var existing))
        {
            return existing;
        }

        var policy = policies.GetValueOrDefault(providerId) ?? ConservativeDefault(providerId);

        var created = new Bucket
        {
            ProviderId = providerId,
            Policy = policy,
            Tokens = policy.BurstCapacity,
            Capacity = policy.BurstCapacity,

            // Stamped now, not left at the default. Refill computes elapsed time since
            // this instant, and a default stamp reads as "about two thousand years have
            // passed" — which refills a brand-new bucket to the brim on its first
            // snapshot, and refills it *back* to the brim after OnThrottled just drained
            // it. The drain is the whole reason a 429 costs us anything, so the bug would
            // present as a provider that ignores its own rate limit.
            LastRefill = clock.UtcNow,
        };

        buckets[providerId] = created;
        return created;
    }

    /// <summary>
    /// A provider with no declared policy gets a conservative one rather than no limit.
    /// A provider this build does not know about is a misconfiguration, and the worst
    /// response to a misconfiguration is unlimited traffic towards a third party.
    /// </summary>
    private static ProviderRateLimit ConservativeDefault(string providerId) => new()
    {
        RequestsPerMinute = 30,
        BurstCapacity = 5,
    };

    private void Refill(Bucket bucket)
    {
        var now = clock.UtcNow;
        var elapsed = (now - bucket.LastRefill).TotalSeconds;

        if (elapsed <= 0)
        {
            return;
        }

        bucket.LastRefill = now;
        bucket.Tokens = Math.Min(bucket.Capacity, bucket.Tokens + (elapsed * bucket.RefillPerSecond));
    }

    private static ProviderRateLimitSnapshot Snapshot(Bucket bucket) => new()
    {
        ProviderId = bucket.ProviderId,
        RequestsPerMinute = bucket.Policy?.RequestsPerMinute ?? 0,
        BurstCapacity = bucket.Capacity,
        AvailableTokens = Math.Round(bucket.Tokens, 2),
        ThrottledUntil = bucket.ThrottledUntil == default ? null : bucket.ThrottledUntil,
        ServerReportedRemaining = bucket.ServerRemaining,
    };

    private sealed class Bucket
    {
        public required string ProviderId { get; init; }

        public ProviderRateLimit? Policy { get; init; }

        public int Capacity { get; init; }

        public double Tokens { get; set; }

        public DateTimeOffset LastRefill { get; set; }

        public DateTimeOffset ThrottledUntil { get; set; }

        public int? ServerRemaining { get; set; }

        public DateTimeOffset? ServerResetAt { get; set; }

        public double RefillPerSecond => Math.Max(0.001d, (Policy?.RequestsPerMinute ?? 30) / 60d);
    }
}

internal static partial class Log
{
    [LoggerMessage(LogLevel.Debug, "Aguardando {Milliseconds:0} ms por um token do provider {ProviderId}.")]
    public static partial void Waiting(ILogger logger, string providerId, double milliseconds);

    [LoggerMessage(LogLevel.Warning, "Provider {ProviderId} limitou a requisição; pausando por {Seconds:0.0}s conforme Retry-After.")]
    public static partial void Throttled(ILogger logger, string providerId, double seconds);
}
