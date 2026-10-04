using Microsoft.Extensions.Configuration;
using RedeNerd.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Providers.CurseForge;
using RedeNerd.Infrastructure.Providers.Http;
using RedeNerd.Infrastructure.Providers.Network;
using RedeNerd.Infrastructure.Providers.RateLimiting;

namespace RedeNerd.Infrastructure.Providers;

public static class AddProviders
{
    /// <summary>
    /// Registers the providers of this phase, their HTTP clients and the pacing
    /// that every call to them goes through.
    ///
    /// Two properties are load-bearing here. Providers are registered as concrete types
    /// and collected by the registry, so a provider that exists in configuration but not
    /// in code is absent rather than half-wired. And every client carries the rate-limit
    /// handler, so a provider added later cannot ship without pacing by omission — the
    /// failure mode that only shows up as a ban weeks later.
    /// </summary>
    public static IServiceCollection AddModpackProviders(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<CurseForgeOptions>(configuration.GetSection(CurseForgeOptions.SectionName));

        // Policies, not providers. A limiter built from live providers needs a provider
        // to build a bucket, and a provider needs the limiter to send a request — the
        // container would refuse to resolve either. The numbers come from the same place
        // the adapters read theirs, so the two cannot disagree.
        services.TryAddSingleton<IProviderRateLimiter>(sp => new TokenBucketRateLimiter(
            ProviderRateLimits.All,
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<TokenBucketRateLimiter>>()));

        // NetworkProvider is not an HttpClient user (it uses EF directly), so it stays
        // a singleton. CurseForgeProvider is HttpClient-backed and must be resolved through
        // the typed client factory — registering it as a singleton creates a cycle
        // (provider needs HttpClient, HttpClient factory needs provider).
        services.TryAddSingleton<NetworkProvider>();

        // The registry and the admin panel consume IModpackProvider. The HttpClient-backed
        // providers are registered as transient via AddHttpClient, so we expose them as
        // the port by resolving the typed client. NetworkProvider is a singleton and is
        // added directly.
        services.AddSingleton<IModpackProvider>(sp => sp.GetRequiredService<NetworkProvider>());
        services.AddTransient<IModpackProvider>(sp => sp.GetRequiredService<CurseForgeProvider>());

        services
            .AddHttpClient<CurseForgeProvider>((sp, http) => ConfigureClient(
                http,
                sp.GetRequiredService<IOptions<CurseForgeOptions>>().Value.BaseUrl,
                sp.GetRequiredService<IOptions<CurseForgeOptions>>().Value.UserAgent))
            .AddHttpMessageHandler(sp => new ProviderRateLimitHandler(
                ModpackSources.CurseForgeId,
                sp.GetRequiredService<IProviderRateLimiter>()))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            });

        return services;
    }

    private static void ConfigureClient(HttpClient http, string baseUrl, string userAgent)
    {
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            http.BaseAddress = new Uri(baseUrl, UriKind.Absolute);
        }

        if (!string.IsNullOrWhiteSpace(userAgent))
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }

        // Infinite, because the timeout that matters belongs to the executor, which
        // budgets the whole call including retries. Two independent timeouts racing is
        // how a call ends with "cancelled" when the caller never cancelled anything.
        http.Timeout = Timeout.InfiniteTimeSpan;

        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");

    }
}
