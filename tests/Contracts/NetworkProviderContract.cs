using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Providers;
using RedeNerd.Infrastructure.Providers.Network;
using RedeNerd.Application.Modpacks;
using RedeNerd.Infrastructure.Providers.RateLimiting;
using Xunit;

namespace RedeNerd.ProviderContractTests;

/// <summary>
/// The Network provider contract test against the real PostgreSQL seed.
/// </summary>
/// <remarks>
/// This test exercises the NetworkProvider against the same database the application
/// uses in production, including the reference data seeded by DatabaseInitializer.
/// It validates that the provider correctly maps the canonical model from the
/// stored rows and that the search/version/deps/download-plan pipeline is faithful.
/// </remarks>
[Collection("Postgres collection")]
public sealed class NetworkProviderContract : ModpackProviderContract
{
    private readonly PostgresFixture _postgres;

    public NetworkProviderContract(PostgresFixture postgres, ITestOutputHelper output)
        : base(output)
    {
        _postgres = postgres;
    }

    public async ValueTask InitializeAsync() => await _postgres.ResetAsync();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822")]
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private IServiceScope? _scope;

    protected override IModpackProvider CreateProvider()
    {
        // Resolve from the root provider. IDbContextFactory is scoped, so we need to
        // keep the scope alive for the test class lifetime. We create it once in the
        // constructor and store it.
        var scope = _postgres.Factory.Services.CreateScope();
        _scope = scope; // Keep alive until Dispose
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RedeNerdDbContext>>();
        var stateStore = scope.ServiceProvider.GetRequiredService<IProviderStateStore>();
        var scopeFactory = scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>();

        // Not IDependencyResolver: the provider is a singleton in production and must
        // not capture a scoped service (the resolver walks the registry that builds
        // the provider — a constructor cycle). It opens its own scope per call.
        return new NetworkProvider(
            dbFactory,
            stateStore,
            NullLogger<NetworkProvider>.Instance,
            scopeFactory);
    }

    protected override bool SupportsSearch => true;

    protected override bool SupportsVersions => true;

    protected override bool SupportsDependencies => true;

    [Fact]
    public async Task The_provider_is_enabled_and_registered()
    {
        Assert.Equal(ModpackSources.NetworkId, Provider.Id);
        Assert.True(Provider.IsEnabled);
        Assert.True(Provider.Capabilities.HasFlag(ProviderCapabilities.Search));
        Assert.True(Provider.Capabilities.HasFlag(ProviderCapabilities.Versions));
        Assert.True(Provider.Capabilities.HasFlag(ProviderCapabilities.Dependencies));
        Assert.True(Provider.Capabilities.HasFlag(ProviderCapabilities.DirectDownloadUrls));
        Assert.True(Provider.Capabilities.HasFlag(ProviderCapabilities.AuthoritativeHashes));
    }

    [Fact]
    public async Task Search_returns_the_seeded_network_modpacks()
    {
var result = await Provider.SearchAsync(
            new ModpackSearchRequest { Query = "", Page = 0, PageSize = 10 },
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.True(result.Items.Count > 0, "O seed deve conter pelo menos um modpack da rede.");
        foreach (var item in result.Items)
        {
            Assert.Equal(ModpackSources.NetworkId, item.Project.Id.ProviderId);
            Assert.False(string.IsNullOrWhiteSpace(item.Project.Id.ExternalId));
            Assert.Equal(ModpackSources.NetworkId, item.Project.Id.ProviderId);
        }
    }

    [Fact]
    public async Task Project_lookup_returns_correct_detail()
    {
        var search = await Provider.SearchAsync(
            new ModpackSearchRequest { Query = "", Page = 0, PageSize = 1 },
            TestContext.Current.CancellationToken);

        var externalId = search.Items.First().Project.Id.ExternalId;
        var project = await Provider.GetProjectAsync(externalId, TestContext.Current.CancellationToken);

        Assert.NotNull(project);
        Assert.Equal(externalId, project!.Id.ExternalId);
        Assert.Equal(ModpackSources.NetworkId, project.Id.ProviderId);
        Assert.False(string.IsNullOrWhiteSpace(project.Name));
    }

    [Fact]
    public async Task Versions_have_authoritative_hashes_and_download_urls()
    {
        var search = await Provider.SearchAsync(
            new ModpackSearchRequest { Query = "", Page = 0, PageSize = 1 },
            TestContext.Current.CancellationToken);

        var externalId = search.Items.First().Project.Id.ExternalId;
        var versions = await Provider.GetVersionsAsync(externalId, TestContext.Current.CancellationToken);

        Assert.True(versions.Count > 0);
        var withFiles = versions.FirstOrDefault(v => v.Files.Count > 0);
        Assert.NotNull(withFiles);

        Assert.All(withFiles!.Files, file =>
        {
            Assert.StartsWith("https://", file.DownloadUrl!, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(file.StrongestHash);
        });
    }

    [Fact]
    public async Task A_download_plan_is_https_and_has_relative_paths()
    {
        var search = await Provider.SearchAsync(
            new ModpackSearchRequest { Query = "", Page = 0, PageSize = 1 },
            TestContext.Current.CancellationToken);

        var externalId = search.Items.First().Project.Id.ExternalId;
        var versions = await Provider.GetVersionsAsync(externalId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault(v => v.Files.Count > 0);
        Assert.NotNull(version);

        var plan = await Provider.CreateDownloadPlanAsync(version!, TestContext.Current.CancellationToken);

        Assert.NotEmpty(plan.Items);
        foreach (var item in plan.Items)
        {
            Assert.StartsWith("https://", item.Url, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("..", item.Path, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_rate_limit_matches_the_declared_policy()
    {
        Assert.Equal(600, Provider.RateLimit.RequestsPerMinute);
        Assert.Equal(100, Provider.RateLimit.BurstCapacity);
        Assert.Equal(
            Provider.RateLimit.RequestsPerMinute,
            ProviderRateLimits.Network.RequestsPerMinute);
    }
}