using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using Xunit;

namespace RedeNerd.UnitTests.Providers;

/// <summary>
/// The executor's retry, timeout and circuit-breaker policy
/// (ARCHITECTURE.md §3.4).
///
/// The one behaviour that is a correctness question rather than a tuning choice is the
/// 429: a rate-limited provider must be left alone, because the retry that "fixes" a
/// 429 is the request that gets the account banned. The rest of these tests exist to
/// keep that from being "fixed" later by someone tidying up the catch clauses.
/// </summary>
public sealed class ProviderExecutorTests
{
    [Fact]
    public async Task A_rate_limited_provider_is_not_retried()
    {
        var calls = 0;
        var provider = Enabled();

        var outcome = await Sut(provider).ExecuteAsync<int>(
            provider,
            _ =>
            {
                calls++;
                throw new ProviderRateLimitException("curseforge", TimeSpan.FromSeconds(30));
            },
            "search",
            TestContext.Current.CancellationToken);

        outcome.Success.Should().BeFalse();
        outcome.IsTransient.Should().BeTrue();
        outcome.RateLimited.Should().BeTrue();
        outcome.Attempts.Should().Be(1);

        // The single most important assertion in this file. Three attempts would mean
        // three times the traffic against a provider that just asked for less.
        calls.Should().Be(1);
    }

    [Fact]
    public async Task A_rate_limited_outcome_carries_the_providers_own_retry_after()
    {
        var provider = Enabled();
        var clock = new TestClock();

        var outcome = await Sut(provider, clock).ExecuteAsync<int>(
            provider,
            _ => throw new ProviderRateLimitException("curseforge", TimeSpan.FromSeconds(90)),
            "search",
            TestContext.Current.CancellationToken);

        // The wait belongs to the provider's accounting. Inventing our own shorter one
        // is the behaviour that gets accounts suspended.
        outcome.RetryAfter.Should().BeCloseTo(
            clock.UtcNow.AddSeconds(90),
            TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_rate_limit_does_not_open_the_circuit()
    {
        var executor = Sut(Enabled());

        for (var i = 0; i < 8; i++)
        {
            await executor.ExecuteAsync<int>(
                ExecutedProvider,
                _ => throw new ProviderRateLimitException("curseforge", TimeSpan.FromSeconds(5)),
                "search",
                TestContext.Current.CancellationToken);
        }

        // A provider that is merely rate limited is healthy. Opening the circuit would
        // take it out of search for 30 seconds on top of a pause the provider already
        // asked for, and would report it as failing when it is only busy.
        var afterwards = await executor.ExecuteAsync<int>(
            ExecutedProvider,
            _ => Task.FromResult(42),
            "search",
            TestContext.Current.CancellationToken);

        afterwards.ShortCircuited.Should().BeFalse();
        afterwards.Success.Should().BeTrue();
        afterwards.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task A_transient_failure_is_retried_and_can_succeed()
    {
        var attempts = 0;

        var outcome = await Sut(Enabled()).ExecuteAsync(
            ExecutedProvider,
            _ => ++attempts < 3
                ? throw new HttpRequestException("conexão encerrada")
                : Task.FromResult(42),
            "search",
            TestContext.Current.CancellationToken);

        outcome.Success.Should().BeTrue();
        outcome.Attempts.Should().Be(3);
        attempts.Should().Be(3);
    }

    [Fact]
    public async Task A_permanent_failure_is_not_retried()
    {
        var attempts = 0;

        var outcome = await Sut(Enabled()).ExecuteAsync<int>(
            ExecutedProvider,
            _ =>
            {
                attempts++;
                throw new HttpRequestException("não encontrado", null, HttpStatusCode.NotFound);
            },
            "search",
            TestContext.Current.CancellationToken);

        // 404 does not become a 404. Retrying it wastes the caller's budget and, on a
        // fan-out search, the provider's too.
        attempts.Should().Be(1);
        outcome.Success.Should().BeFalse();
        outcome.IsTransient.Should().BeFalse();
    }

    [Fact]
    public async Task A_disabled_provider_is_never_called()
    {
        var provider = Enabled(isEnabled: false);
        var called = false;

        var outcome = await Sut(provider).ExecuteAsync(
            provider,
            _ =>
            {
                called = true;
                return Task.FromResult(1);
            },
            "search",
            TestContext.Current.CancellationToken);

        // The whole point of the toggle: an operator can take a provider out of rotation
        // without redeploying, and the adapter must not be entered at all.
        called.Should().BeFalse();
        outcome.Attempts.Should().Be(0);
        outcome.Error.Should().Be("Provider desativado.");
    }

    [Fact]
    public async Task Repeated_transient_failures_open_the_circuit_and_short_circuit_later_calls()
    {
        var provider = Enabled();
        var executor = Sut(provider);

        for (var i = 0; i < 5; i++)
        {
            await executor.ExecuteAsync<int>(
                provider,
                _ => throw new HttpRequestException("conexão encerrada"),
                "search",
                TestContext.Current.CancellationToken);
        }

        var outcome = await executor.ExecuteAsync<int>(
            provider,
            _ => Task.FromResult(1),
            "search",
            TestContext.Current.CancellationToken);

        outcome.ShortCircuited.Should().BeTrue();
        outcome.Attempts.Should().Be(0);
        outcome.Error.Should().Be("Circuito aberto.");
    }

    [Fact]
    public async Task The_circuit_is_per_provider()
    {
        var failing = Enabled(id: "curseforge");
        var healthy = Enabled(id: "network");
        var executor = Sut(failing);

        for (var i = 0; i < 5; i++)
        {
            await executor.ExecuteAsync<int>(
                failing,
                _ => throw new HttpRequestException("conexão encerrada"),
                "search",
                TestContext.Current.CancellationToken);
        }

        var outcome = await executor.ExecuteAsync<int>(
            healthy,
            _ => Task.FromResult(7),
            "search",
            TestContext.Current.CancellationToken);

        // One provider being down must not remove another from the fan-out search.
        outcome.Success.Should().BeTrue();
        outcome.Value.Should().Be(7);
    }

    private static StubProvider ExecutedProvider { get; } = Enabled();

    private static ProviderExecutor Sut(StubProvider provider, TestClock? clock = null) =>
        new(
            NullLogger<ProviderExecutor>.Instance,
            clock ?? new TestClock(),
            Options.Create(new ProviderExecutorOptions
            {
                MaxAttempts = 3,
                MaxBackoff = TimeSpan.FromMilliseconds(5),
                Timeout = TimeSpan.FromSeconds(10),
                RequestTimeout = TimeSpan.FromSeconds(5),
                CircuitBreakerThreshold = 5,
                CircuitBreakerBreakDuration = TimeSpan.FromSeconds(30),
            }));

    private static StubProvider Enabled(string id = "curseforge", bool isEnabled = true) => new()
    {
        Id = id,
        IsEnabledValue = isEnabled,
    };

    private sealed class StubProvider : IModpackProvider
    {
        public string Id { get; init; } = "curseforge";

        public string DisplayName => Id;

        public bool IsEnabledValue { get; init; } = true;

        public bool IsEnabled => IsEnabledValue;

        public ProviderCapabilities Capabilities => ProviderCapabilities.Search;

        public ProviderRateLimit RateLimit { get; } = new() { RequestsPerMinute = 2400, BurstCapacity = 40 };

        public Task<ModpackSearchResult> SearchAsync(ModpackSearchRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ModpackProject?> GetProjectAsync(string projectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ModpackVersion>> GetVersionsAsync(string projectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ModpackVersion?> GetVersionAsync(string projectId, string versionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DependencyResolutionResult> ResolveDependenciesAsync(ModpackVersion version, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DownloadPlan> CreateDownloadPlanAsync(ModpackVersion version, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
