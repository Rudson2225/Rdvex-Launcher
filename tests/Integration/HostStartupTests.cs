using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Application.Auth;
using RedeNerd.Application.Instances;
using RedeNerd.Application.Providers;
using RedeNerd.Infrastructure.Persistence;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// Boots the API the way a developer boots it — environment Development — and
/// makes the container resolve.
///
/// The suite's own host runs as "Testing" on purpose, and that is exactly the
/// hole this test closes: scope validation is on only in Development, so a
/// singleton that needs a scoped service (or one that is not registered at all)
/// takes the real API down at startup while every other test in this assembly
/// keeps passing. That happened once — the launch service pointed at a process
/// executor nothing registered, and the DbContext options were scoped under
/// singletons — and nothing here caught it.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class HostStartupTests
{
    private readonly AuthApiFixture _fixture;

    public HostStartupTests(AuthApiFixture fixture) => _fixture = fixture;

    [Fact]
    public void The_development_host_resolves_every_shared_service()
    {
        // The connection string the running suite already migrated, so this second
        // host applies nothing and races nobody.
        ApiFactory.PublishConfiguration(_fixture.Postgres.ConnectionString);

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Development"));

        var root = factory.Services;

        // Without this, the two assertions below could pass on a host that quietly
        // stopped validating — the very property the test exists to guarantee.
        Assert.Throws<InvalidOperationException>(
            () => root.GetRequiredService<IAuthService>());

        Assert.NotNull(root.GetRequiredService<ILaunchService>());
        Assert.NotNull(root.GetRequiredService<IModpackProviderRegistry>());
        Assert.NotNull(root.GetRequiredService<IDbContextFactory<RedeNerdDbContext>>());
    }
}
