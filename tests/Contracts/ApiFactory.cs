using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Api;

namespace RedeNerd.ProviderContractTests;

/// <summary>
/// Boots the real API against the real database for contract tests.
///
/// The signing key and the secret-protection key are generated per run and
/// injected in memory. They are real values satisfying the real validation.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static string MasterKey { get; } = Convert.ToBase64String(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public static string SigningKey { get; } = Convert.ToBase64String(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(64));

    public static void PublishConfiguration(string connectionString)
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", connectionString);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("SecretProtection__MasterKey", MasterKey);
        Environment.SetEnvironmentVariable("DataProtection__KeysPath", Path.Combine(Path.GetTempPath(), "rn-test-keys"));
        Environment.SetEnvironmentVariable("RateLimiting__AuthPermitsPerMinute", "100000");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
    }
}