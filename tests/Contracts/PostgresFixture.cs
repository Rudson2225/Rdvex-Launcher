using System.Data.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rdvex.Infrastructure.Persistence;
using Respawn;
using Respawn.Graph;

namespace Rdvex.ProviderContractTests;

/// <summary>
/// The real PostgreSQL the contract tests run against.
///
/// Uses the same embedded server as the integration tests. The connection string is
/// supplied by <c>RDVEX_TEST_POSTGRES</c> and defaults to the embedded server
/// <c>scripts/db.sh</c> starts.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string DefaultConnectionString =
        "Host=127.0.0.1;Port=5433;Database=rdvex_test;Username=postgres";

    public string ConnectionString { get; private set; } = null!;

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    private Respawner? _respawner;
    private DbConnection? _connection;

    public async ValueTask InitializeAsync()
    {
        ConnectionString = Environment.GetEnvironmentVariable("RDVEX_TEST_POSTGRES")
            ?? DefaultConnectionString;

        // IMPORTANT: Set environment BEFORE creating the factory, same as Integration tests.
        // The factory reads configuration at construction time, so the connection string
        // must already be in the environment.
        ApiFactory.PublishConfiguration(ConnectionString);

        Factory = new ApiFactory();
        await Factory.Services.GetRequiredService<RdvexDbContext>().Database.MigrateAsync(TestContext.Current.CancellationToken);
        // The provider contract reads the reference catalogue, so the database
        // must actually contain it. Seeding here keeps this project independent
        // of whether the integration suite happened to run first.
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>()
                .SeedAsync(TestContext.Current.CancellationToken);
        }

        var connection = new Npgsql.NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        _connection = connection;

        // Tables that hold seed/reference data and must survive ResetAsync.
        // The seed runs once in InitializeAsync; ResetAsync only truncates
        // test-generated data so tests stay isolated without re-seeding.
        var tablesToIgnore = new[]
        {
            new Table("__EFMigrationsHistory"),
            new Table("modpack_projects"),
            new Table("modpack_versions"),
            new Table("modpack_files"),
            new Table("modpack_dependencies"),
            new Table("provider_states"),
            new Table("provider_credentials"),
        };

        _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            TablesToIgnore = tablesToIgnore,
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_respawner is not null && _connection is not null)
        {
            await _respawner.ResetAsync(_connection);
        }
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }
    }

    public async Task ResetAsync()
    {
        if (_respawner is not null && _connection is not null)
        {
            await _respawner.ResetAsync(_connection);
        }
        // Seed tables are preserved by TablesToIgnore; no re-seed needed.
    }
}

[CollectionDefinition("Postgres collection")]
public sealed class PostgresFixtureShared : ICollectionFixture<PostgresFixture>
{
}