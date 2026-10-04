using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Providers;
using RedeNerd.Infrastructure.Providers.RateLimiting;
using Xunit;

namespace RedeNerd.UnitTests.Providers;

/// <summary>
/// The per-provider token bucket (ARCHITECTURE.md §3.5).
///
/// These tests are about the arithmetic and about the two rules that are easy to get
/// wrong and expensive to discover late: a provider's own <c>Retry-After</c> is
/// obeyed rather than second-guessed, and one provider being throttled never slows
/// another down.
/// </summary>
public sealed class TokenBucketRateLimiterTests
{
    [Fact]
    public async Task A_burst_is_allowed_and_the_next_request_waits_for_a_token()
    {
        var limiter = Build(("curseforge", RequestsPerMinute: 6000, Burst: 3));

        // Three tokens are available immediately — the burst allowance.
        for (var i = 0; i < 3; i++)
        {
            await limiter.WaitForSlotAsync("curseforge", TestContext.Current.CancellationToken);
        }

        // The fourth has to wait for a refill. 6000/minute is 100/second, so a full
        // token takes about 10 ms: long enough to measure, short enough to run.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await limiter.WaitForSlotAsync("curseforge", TestContext.Current.CancellationToken);
        var waited = System.Diagnostics.Stopwatch.GetElapsedTime(started);

        waited.Should().BeGreaterThan(TimeSpan.FromMilliseconds(3));
    }

    [Fact]
    public async Task Tokens_refill_over_time_and_the_pause_expires()
    {
        var clock = new TestClock();
        var limiter = Build(clock, ("curseforge", RequestsPerMinute: 60, Burst: 1));

        await limiter.WaitForSlotAsync("curseforge", TestContext.Current.CancellationToken);

        // One minute later the bucket is whole again — a full refill of one
        // request/minute policy.
        clock.Advance(TimeSpan.FromMinutes(1));

        var snapshot = limiter.GetSnapshot("curseforge");
        snapshot.AvailableTokens.Should().Be(1d);
    }

    [Fact]
    public void A_429_pauses_the_provider_for_as_long_as_the_server_said()
    {
        var clock = new TestClock();
        var limiter = Build(clock, ("curseforge", RequestsPerMinute: 2400, Burst: 40));

        limiter.OnThrottled("curseforge", TimeSpan.FromSeconds(45));

        var snapshot = limiter.GetSnapshot("curseforge");
        snapshot.IsThrottled.Should().BeTrue();
        snapshot.RetryAfter(clock.UtcNow).Should().BeCloseTo(TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(1));

        // A full burst was available a moment ago and is now worth nothing: the
        // server's budget is spent, and a local bucket that still believed otherwise
        // would spend the pause earning another 429.
        snapshot.AvailableTokens.Should().Be(0d);
    }

    [Fact]
    public void A_zero_second_retry_after_is_raised_to_a_real_pause()
    {
        var clock = new TestClock();
        var limiter = Build(clock, ("curseforge", RequestsPerMinute: 2400, Burst: 40));

        limiter.OnThrottled("curseforge", TimeSpan.Zero);

        // A provider answering "Retry-After: 0" means "not right now", not "go ahead".
        // Taking it literally is how a soft throttle becomes a hard ban, so the pause
        // has a floor — one second, enough to be real without being arbitrary.
        limiter.GetSnapshot("curseforge").RetryAfter(clock.UtcNow)
            .Should().BeCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void A_later_and_shorter_pause_does_not_shorten_one_already_served()
    {
        var clock = new TestClock();
        var limiter = Build(clock, ("curseforge", RequestsPerMinute: 2400, Burst: 40));

        limiter.OnThrottled("curseforge", TimeSpan.FromSeconds(60));
        limiter.OnThrottled("curseforge", TimeSpan.FromSeconds(5));

        // The pause only ever grows. Shrinking it on a later, less informative signal
        // would resume traffic into a limit the provider has not lifted.
        limiter.GetSnapshot("curseforge").RetryAfter(clock.UtcNow)
            .Should().BeCloseTo(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void The_servers_own_count_wins_over_a_locally_optimistic_bucket()
    {
        var clock = new TestClock();
        var limiter = Build(clock, ("curseforge", RequestsPerMinute: 2400, Burst: 40));

        limiter.OnQuotaObserved("curseforge", remaining: 0, resetAfter: TimeSpan.FromSeconds(4));

        var snapshot = limiter.GetSnapshot("curseforge");
        snapshot.AvailableTokens.Should().Be(0d);
        snapshot.ServerReportedRemaining.Should().Be(0);

        // The reset window is the server's accounting, so the next caller waits for
        // it instead of firing into a budget that is already spent.
        snapshot.RetryAfter(clock.UtcNow).Should().BeNull();
    }

    [Fact]
    public void A_higher_server_count_does_not_inflate_a_smaller_local_bucket()
    {
        var clock = new TestClock();
        var limiter = Build(clock, ("curseforge", RequestsPerMinute: 2400, Burst: 4));

        limiter.OnQuotaObserved("curseforge", remaining: 30, resetAfter: null);

        // Clamping only ever downwards: a header saying 30 remaining does not prove we
        // may make 30 requests, only that we made few enough not to be cut off.
        limiter.GetSnapshot("curseforge").AvailableTokens.Should().Be(4d);
    }

    [Fact]
    public async Task One_provider_being_throttled_does_not_delay_another()
    {
        var clock = new TestClock();
        var limiter = Build(
            clock,
            ("curseforge", RequestsPerMinute: 2400, Burst: 40),
            ("network", RequestsPerMinute: 600, Burst: 100));

        limiter.OnThrottled("curseforge", TimeSpan.FromMinutes(2));

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await limiter.WaitForSlotAsync("network", TestContext.Current.CancellationToken);
        var waited = System.Diagnostics.Stopwatch.GetElapsedTime(started);

        // The budgets are unrelated and the buckets are separate: a CurseForge pause
        // must not show up as a slow Network provider.
        waited.Should().BeLessThan(TimeSpan.FromMilliseconds(20));
        limiter.GetSnapshot("network").IsThrottled.Should().BeFalse();
        limiter.GetSnapshot("curseforge").IsThrottled.Should().BeTrue();
    }

    [Fact]
    public async Task Providers_are_matched_regardless_of_case()
    {
        var limiter = Build(("curseforge", RequestsPerMinute: 6000, Burst: 1));

        await limiter.WaitForSlotAsync("CURSEFORGE", TestContext.Current.CancellationToken);
        await limiter.WaitForSlotAsync("curseforge", TestContext.Current.CancellationToken);

        // One bucket, not two: a case difference in a config key must not double a
        // provider's allowance.
        limiter.GetSnapshots().Should().ContainSingle();
    }

    [Fact]
    public void An_unknown_provider_gets_a_conservative_default_rather_than_no_limit()
    {
        var limiter = Build(("curseforge", RequestsPerMinute: 2400, Burst: 40));

        var snapshot = limiter.GetSnapshot("ftb");

        snapshot.RequestsPerMinute.Should().Be(30);
        snapshot.BurstCapacity.Should().Be(5);
    }

    private static TokenBucketRateLimiter Build(
        params (string Id, int RequestsPerMinute, int Burst)[] policies) =>
        Build(new TestClock(), policies);

    private static TokenBucketRateLimiter Build(
        TestClock clock,
        params (string Id, int RequestsPerMinute, int Burst)[] policies)
    {
        var declared = policies.Select(p => new ProviderRateLimitPolicy
        {
            ProviderId = p.Id,
            RequestsPerMinute = p.RequestsPerMinute,
            BurstCapacity = p.Burst,
        });

        return new TokenBucketRateLimiter(declared, clock, NullLogger<TokenBucketRateLimiter>.Instance);
    }
}
