using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Infrastructure.Persistence;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// The auth rate limit, at a limit a test can actually reach.
///
/// The shared host runs with the limit raised out of the way, so this class brings
/// its own: its own host, its own database, and a permit count small enough to
/// exhaust in a handful of requests. A separate database is not tidiness — two hosts
/// applying migrations to the same one is the duplicate-seed failure this suite
/// already learned about.
///
/// The whole <c>/api/auth</c> surface shares one bucket, so the budget is spent by
/// the setup too. With <see cref="Permits"/> permits: registering and signing in an
/// account costs two, leaving four logins before the bucket is empty. Every test
/// below does its arithmetic in that order and says so.
/// </summary>
public sealed class RateLimitFixture : IAsyncLifetime
{
    /// <summary>Two spent on registering and signing in, four left to spend.</summary>
    public const int Permits = 6;

    /// <summary>What the setup in a test costs before the measurement starts.</summary>
    public const int SetupDraws = 2;

    private PostgresFixture? _db;
    private string? _savedTestConnection;

    public ApiFactory Factory { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    /// <summary>
    /// Builds a host with a full budget.
    ///
    /// The limiter's window lives in the host's memory, and its partition is the
    /// request's address — which a test server has none of, so every request in a run
    /// lands in the same bucket. A budget spent by one test is therefore still spent
    /// when the next one starts, and a fresh host per test is the only way to give
    /// each of them the whole allowance. It also keeps the tests independent of the
    /// order xUnit happens to pick.
    /// </summary>
    public async Task RestartAsync()
    {
        if (Factory is not null)
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }

        Factory = new ApiFactory();
        Client = Factory.CreateClient();

        await _db!.ResetAsync();
    }

    public async ValueTask InitializeAsync()
    {
        _savedTestConnection = Environment.GetEnvironmentVariable("REDENERD_TEST_POSTGRES");

        var baseConnection = _savedTestConnection ?? PostgresFixture.DefaultConnectionString;
        var dedicated = new Npgsql.NpgsqlConnectionStringBuilder(baseConnection)
        {
            Database = "redenerd_test_rate",
        }.ConnectionString;

        Environment.SetEnvironmentVariable("REDENERD_TEST_POSTGRES", dedicated);

        _db = new PostgresFixture();
        await _db.InitializeAsync();

        ApiFactory.PublishConfiguration(_db.ConnectionString);

        // Published after the connection string and immediately before the host is
        // built, because the host reads the environment once, at startup.
        Environment.SetEnvironmentVariable(
            "RateLimiting__AuthPermitsPerMinute",
            Permits.ToString(System.Globalization.CultureInfo.InvariantCulture));

        await RestartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();

        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        if (_db is not null)
        {
            await _db.DisposeAsync();
        }

        Environment.SetEnvironmentVariable("REDENERD_TEST_POSTGRES", _savedTestConnection);
    }

    public async Task<T> WithDbAsync<T>(Func<RedeNerdDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();

        return await action(scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>());
    }

    public async Task WithDbAsync(Func<RedeNerdDbContext, Task> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();

        await action(scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>());
    }
}

/// <summary>
/// What the limit actually protects.
///
/// The interesting property is not that a 429 happens — it is what the limiter sits
/// in front of. Because it runs before the credentials are examined, exhausting the
/// budget costs the real user nothing: the attempt is not counted as a failure, so an
/// attacker who burns the quota cannot lock a player out of their own account.
/// </summary>
public sealed class RateLimitingTests(RateLimitFixture fixture) : IClassFixture<RateLimitFixture>, IAsyncLifetime
{
    private const string WrongPassword = "senha-errada-de-proposito";

    public async ValueTask InitializeAsync() => await fixture.RestartAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_budget_runs_out_and_the_server_says_so()
    {
        var statuses = new List<HttpStatusCode>();

        for (var attempt = 0; attempt < RateLimitFixture.Permits + 1; attempt++)
        {
            using var response = await fixture.Client.PostAsJsonAsync(
                "/api/auth/login",
                new { userName = "ines", password = WrongPassword },
                TestContext.Current.CancellationToken);

            statuses.Add(response.StatusCode);
        }

        // The account does not exist, so the first ones are refused by the service and
        // the status of those is not what this test is about. The last is refused by
        // the limiter, and the one before it is not: the boundary is exact.
        Assert.NotEqual(HttpStatusCode.TooManyRequests, statuses[^2]);
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    [Fact]
    public async Task The_limit_refuses_even_a_correct_password()
    {
        var client = await AuthApiFixture.RegisterAndLoginAsync(fixture.Client, "joao");

        // Four draws left after the setup. All four are good passwords, so nothing
        // here is a failed attempt and the account is never in danger.
        for (var attempt = 0; attempt < RateLimitFixture.Permits - RateLimitFixture.SetupDraws; attempt++)
        {
            using var allowed = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { userName = "joao", password = AuthApiFixture.Password },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "joao", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        // The right password, refused: the limiter is ahead of the credential check,
        // which is the whole point. A limit applied after the password was verified
        // would bound nothing, because verifying it is the expensive part.
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    [Fact]
    public async Task The_refused_attempt_is_not_counted_as_a_failure()
    {
        var client = await AuthApiFixture.RegisterAndLoginAsync(fixture.Client, "bruna");

        for (var attempt = 0; attempt < RateLimitFixture.Permits - RateLimitFixture.SetupDraws; attempt++)
        {
            using var allowed = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { userName = "bruna", password = WrongPassword },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, allowed.StatusCode);
        }

        var before = await fixture.WithDbAsync(db => db.Users
            .Where(u => u.UserName == "bruna")
            .Select(u => new { u.FailedLoginCount, u.LockedOutUntil })
            .SingleAsync(TestContext.Current.CancellationToken));

        // Four failures against a threshold of five: the next one would lock the
        // account. This is the request that would have done it.
        Assert.Equal(4, before.FailedLoginCount);
        Assert.Null(before.LockedOutUntil);

        using var refused = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "bruna", password = WrongPassword },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);

        await fixture.WithDbAsync(async db =>
        {
            var after = await db.Users
                .Where(u => u.UserName == "bruna")
                .Select(u => new { u.FailedLoginCount, u.LockedOutUntil })
                .SingleAsync(TestContext.Current.CancellationToken);

            // Had the refused attempt been counted, the account would now be locked
            // out. It did not reach the service, so it did not happen — which means
            // spending the budget from an attacker's address cannot deny service to
            // the person who owns the account.
            Assert.Equal(before.FailedLoginCount, after.FailedLoginCount);
            Assert.Null(after.LockedOutUntil);
        });
    }

    [Fact]
    public async Task A_refused_request_delivers_no_session_and_mints_no_token()
    {
        var client = await AuthApiFixture.RegisterAndLoginAsync(fixture.Client, "caio");

        for (var attempt = 0; attempt < RateLimitFixture.Permits - RateLimitFixture.SetupDraws; attempt++)
        {
            using var allowed = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { userName = "caio", password = AuthApiFixture.Password },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var before = await fixture.WithDbAsync(db => db.RefreshTokens
            .CountAsync(t => t.RevokedAt == null, TestContext.Current.CancellationToken));

        using var refused = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "caio", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.False(refused.Headers.Contains("Set-Cookie"), "Um 429 não pode entregar um cookie de sessão.");

        var after = await fixture.WithDbAsync(db => db.RefreshTokens
            .CountAsync(t => t.RevokedAt == null, TestContext.Current.CancellationToken));

        Assert.Equal(before, after);
    }
}
