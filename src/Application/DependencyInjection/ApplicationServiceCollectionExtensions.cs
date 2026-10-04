using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Instances;
using RedeNerd.Application.Modpacks;
using RedeNerd.Application.Modpacks.Search;
using RedeNerd.Application.Providers;

namespace RedeNerd.Application.DependencyInjection;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<ProviderExecutorOptions>(configuration.GetSection("Providers:Executor"));
        services.AddSingleton<IClock, SystemClock>();
        services.TryAddSingleton(TimeProvider.System);
        // One executor for the whole process. Per-provider circuit state is
        // meaningful; a fresh executor per call would make it meaningless.
        services.AddSingleton<IProviderExecutor, ProviderExecutor>();

        services.AddScoped<SearchModpacksHandler>();

        // Dependency Resolver
        services.Configure<DependencyResolverOptions>(configuration.GetSection("DependencyResolver"));
        services.AddScoped<IDependencyResolver, DependencyResolver>();

        // Compatibility Engine
        services.AddScoped<ICompatibilityEngine, CompatibilityEngine>();

        // Mod loader catalogue (FASE 7: Dependency + Compatibility). The
        // catalogue is metadata only: upstream JSON/XML parsed into releases.
        // Downloaded bytes are moved by IModLoaderInstaller in Infrastructure.
        services.Configure<ModLoaderCatalogueOptions>(configuration.GetSection(ModLoaderCatalogueOptions.SectionName));
        services.AddHttpClient<IModLoaderCatalogue, ModLoaderCatalogue>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        return services;
    }
}
