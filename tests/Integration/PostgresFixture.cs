using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Infrastructure.Persistence;
using Respawn;
using Respawn.Graph;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// The real PostgreSQL the auth tests run against.
///
/// A real server, not an in-memory substitute. The behaviour under test is mostly
/// SQL semantics that only a real engine has: the partial unique index on
/// <c>email IS NOT NULL</c>, the atomic <c>ExecuteUpdate</c> that lets exactly one
/// racing client consume a recovery code, the jsonb columns. An in-memory provider
/// would pass tests that the deployed system would fail.
///
/// The connection string is supplied by <c>REDENERD_TEST_POSTGRES</c> and defaults
/// to the embedded server <c>scripts/db.sh</c> starts, so the suite runs on a bare
/// checkout with one command.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>
    /// A separate database from development. Tests truncate rows, promote accounts
    /// to SuperAdmin and exhaust the lockout counter; none of that may touch a
    /// developer's working data.
    /// </summary>
    public const string DefaultConnectionString =
        "Host=127.0.0.1;Port=5433;Database=redenerd_test;Username=postgres";

    public string ConnectionString { get; private set; } = null!;

    private Respawner? _respawner;
    private DbConnection? _connection;


    public async ValueTask InitializeAsync()
    {
        ConnectionString = Environment.GetEnvironmentVariable("REDENERD_TEST_POSTGRES")
            ?? DefaultConnectionString;

        // The schema is created by the API host on boot, which is the same code path
        // production uses. This only waits for the server to accept connections:
        // if the database is missing, Migrate creates it.
        await WaitForServerAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private DbConnection Connection =>
        _connection ?? throw new InvalidOperationException("ResetAsync precisa rodar antes de usar a conexão.");

    /// <summary>
    /// Empties every table between tests, leaving the schema in place.
    ///
    /// Truncate rather than drop-and-recreate: the migration is applied once and
    /// re-running it per test would make the suite slower than the thing it
    /// verifies, and would hide a migration that only applies to an empty database.
    /// </summary>
    public async Task ResetAsync()
    {
        if (_respawner is null)
        {
            var connection = new Npgsql.NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            _connection = connection;

            _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
            {
                DbAdapter = DbAdapter.Postgres,

                // The audit trail is a product of the auth flow, not a fixture: the
                // tests assert on it, so it is cleaned like everything else — a
                // prior run's rows leaking into this run's counts would turn a real
                // regression into an unexplained one, and the reverse.
                TablesToIgnore = ["__EFMigrationsHistory"],
            });
        }

        await _respawner.ResetAsync(Connection);
    }

    /// <summary>
    /// Waits for the server, not for the database.
    ///
    /// The probe connects to the <c>postgres</c> maintenance database: the test
    /// database itself may not exist yet, and EF's Migrate is what creates it when
    /// the host boots. Probing the target instead would either time out on a
    /// perfectly healthy server or — worse — silently skip the wait because
    /// "database does not exist" looks like a connection problem.
    /// </summary>
    private async Task WaitForServerAsync()
    {
        var maintenance = new Npgsql.NpgsqlConnectionStringBuilder(ConnectionString)
        {
            Database = "postgres",
        }.ConnectionString;

        var deadline = DateTime.UtcNow.AddSeconds(60);
        Exception? last = null;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await using var connection = new Npgsql.NpgsqlConnection(maintenance);
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                return;
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or System.Net.Sockets.SocketException)
            {
                last = ex;
                await Task.Delay(500, TestContext.Current.CancellationToken);
            }
        }

        throw new InvalidOperationException(
            $"PostgreSQL de teste indisponível em {ConnectionString}. Suba com ./scripts/db.sh start. {last}");
    }
}

/// <summary>
/// Boots the real API against the real database.
///
/// The signing key and the secret-protection key are generated per run and
/// injected in memory. They are real values satisfying the real validation — a
/// fixed "test" key would be a key in the repository, which is the exact thing
/// §11 control 7 exists to prevent.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    /// <summary>A valid 32-byte base64 key, generated fresh for this run.</summary>
    public static string MasterKey { get; } = Convert.ToBase64String(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    /// <summary>An HMAC-SHA256 key well over the 32-byte minimum.</summary>
    public static string SigningKey { get; } = Convert.ToBase64String(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(64));

    /// <summary>
    /// Publishes the test configuration through the environment.
    ///
    /// The obvious alternatives do not work for a minimal-hosting app whose
    /// configuration is a <c>ConfigurationManager</c> owned by
    /// <c>WebApplicationBuilder</c>: neither
    /// <c>IWebHostBuilder.ConfigureAppConfiguration</c> nor <c>UseSetting</c>
    /// reaches it, and the symptom is an API that starts cheerfully against the
    /// connection string in appsettings.json — pointed at a database on a port
    /// nobody in this test asked for.
    ///
    /// The environment is the one source the entry point is guaranteed to have read
    /// before it executes a single line, and it is how a deployment supplies these
    /// values anyway (§11 control 7). The variables are process-wide, which is
    /// acceptable because every test in this assembly wants the same ones.
    /// </summary>
    public static void PublishConfiguration(string connectionString)
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", connectionString);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("SecretProtection__MasterKey", MasterKey);
        Environment.SetEnvironmentVariable("DataProtection__KeysPath", Path.Combine(Path.GetTempPath(), "rn-test-keys"));

        // The rate limiter has its own test. Left at its production ceiling it would
        // 429 the login tests simply for making more than twenty requests, which
        // says nothing about whether the auth rules are right.
        Environment.SetEnvironmentVariable("RateLimiting__AuthPermitsPerMinute", "100000");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
    }

    /// <summary>Exposes a scope for the assertions that need the DbContext directly.</summary>
    public async Task<T> WithDbAsync<T>(Func<RedeNerdDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>());
    }

    public async Task WithDbAsync(Func<RedeNerdDbContext, Task> action)
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>());
    }
}
