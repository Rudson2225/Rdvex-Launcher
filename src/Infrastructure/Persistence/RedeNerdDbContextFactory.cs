using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace RedeNerd.Infrastructure.Persistence;

/// <summary>
/// Lets <c>dotnet ef</c> build a context without starting the API.
///
/// Design-time only. The connection string is whatever the developer's
/// environment points at — <c>REDENERD_CONNECTION_STRING</c> if set, otherwise the
/// <c>ConnectionStrings:Default</c> in appsettings.Development.json. It is only
/// ever used to read the schema and emit SQL; nothing is written to it.
/// </summary>
public sealed class RedeNerdDbContextFactory : IDesignTimeDbContextFactory<RedeNerdDbContext>
{
    private const string EnvironmentVariable = "REDENERD_CONNECTION_STRING";

    public RedeNerdDbContext CreateDbContext(string[] args)
    {
        var configuration = BuildConfiguration();
        var connectionString = Resolve(configuration);

        var options = new DbContextOptionsBuilder<RedeNerdDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(RedeNerdDbContext).Assembly.FullName))
            .Options;

        return new RedeNerdDbContext(options);
    }

    /// <summary>
    /// Shares resolution with the running app so a migration is never generated
    /// against a different database than the one it will be applied to.
    /// </summary>
    public static string Resolve(IConfiguration configuration)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        var fromConfiguration = configuration.GetConnectionString("Default");
        if (!string.IsNullOrWhiteSpace(fromConfiguration))
        {
            return fromConfiguration;
        }

        throw new InvalidOperationException(
            $"Nenhuma connection string encontrada. Defina {EnvironmentVariable} ou ConnectionStrings:Default.");
    }

    private static IConfiguration BuildConfiguration() => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.Development.json"), optional: true)
        .AddJsonFile("appsettings.json", optional: true)
        .AddJsonFile("appsettings.Development.json", optional: true)
        .AddEnvironmentVariables()
        .Build();
}
