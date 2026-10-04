using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Auth;
using RedeNerd.Application.Providers;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Installations;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Auth;
using RedeNerd.Infrastructure.Authorization;
using RedeNerd.Infrastructure.Options;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Providers;
using RedeNerd.Infrastructure.DownloadEngine;
using RedeNerd.Infrastructure.Java;
using RedeNerd.Infrastructure.InstanceManagerImpl;
using RedeNerd.Infrastructure.Security;
using RedeNerd.Infrastructure.Users;
using RedeNerd.Application.Users;

namespace RedeNerd.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<ISignatureService, Ed25519SignatureService>();
        services.TryAddSingleton<IFileSystem, PhysicalFileSystem>();
        services.TryAddSingleton<IHashService, HashingService>();
        services.TryAddSingleton<IPasswordHasher, PasswordHasher>();

        // Data protection: the key ring is how provider API keys are encrypted at
        // rest. Persisted to disk (or a mounted volume in a container) so a restart
        // does not make every stored key unreadable.
        var dataProtection = services.AddDataProtection()
            .SetApplicationName("RedeNerd");

        var keysPath = configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }

        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();

        services.Configure<ProviderOptions>(configuration.GetSection(ProviderOptions.SectionName));
        services.Configure<ProviderStateOptions>(configuration.GetSection(ProviderStateOptions.SectionName));
        // The state lives in provider_states and is cached in memory. A search asks
        // every provider whether it is on before it can render a page, so the read
        // must not be a database round-trip; the cache is refreshed in the background
        // and the write path updates it after the row commits.
        services.TryAddSingleton<PostgresProviderStateStore>();
        services.TryAddSingleton<IProviderStateStore>(sp => sp.GetRequiredService<PostgresProviderStateStore>());
        services.AddHostedService<ProviderStateRefreshService>();

        // The credential reader takes a context per read from the factory, so it is
        // a singleton: the CurseForge provider is resolved inside the singleton
        // registry, and a scoped reader under it is a scope violation the container
        // refuses as soon as validation is on (Development). The admin service keeps
        // the scoped DbContext — it runs inside a request.
        //
        // A decrypted key still lives in a local for the length of one provider call
        // and no longer.
        services.TryAddSingleton<IProviderCredentialReader, PostgresProviderCredentialReader>();
        services.TryAddScoped<IProviderAdminService, ProviderAdminService>();
        services.TryAddSingleton<ProviderRegistry>();
        services.TryAddSingleton<IModpackProviderRegistry>(sp => sp.GetRequiredService<ProviderRegistry>());

        // Download Engine
        services.Configure<DownloaderOptions>(configuration.GetSection(DownloaderOptions.SectionName));
        services.Configure<DownloadManagerOptions>(configuration.GetSection(DownloadManagerOptions.SectionName));

        services.TryAddSingleton<IDownloadPlanner, DownloadPlanner>();
        services.TryAddSingleton<IDownloadItemStore, InMemoryDownloadQueue>();
        services.TryAddSingleton<IDownloadManager, DownloadManager>();

        // Content addressed store for completed downloads. The root is configurable so a
        // deployment (or a test host) can put it on the disk it wants, and so a test never
        // reads the cache of the developer's real launcher.
        var downloadCacheRoot = configuration[$"{DownloaderOptions.SectionName}:CachePath"];
        services.TryAddSingleton<IDownloadCache>(provider => new FileDownloadCache(
            provider.GetRequiredService<ILogger<FileDownloadCache>>(),
            string.IsNullOrWhiteSpace(downloadCacheRoot) ? null : downloadCacheRoot));

        // Instance Manager
        services.TryAddSingleton<IInstanceVerifier, InstanceVerifier>();
        services.TryAddSingleton<IBackupService, BackupService>();
        services.TryAddSingleton<IInstanceManager, InstanceManager>();
        services.TryAddSingleton<IModManager, ModManager>();
        services.TryAddSingleton<IModLoaderInstaller, ModLoaderInstaller>();

        // Mod loader installer (FASE 7): moves catalogue bytes through the
        // production download engine. The catalogue client itself lives on the
        // Application side (AddApplication) so metadata has no provider leakage.

        // Launch Service.
        //
        // Launching is a client-side act — the player's machine spawns the JVM — but
        // the service lives here so the launcher can reuse it. It is registered for
        // every host anyway, and every host therefore needs an executor: a service
        // that cannot be constructed fails the whole container at startup. This is
        // the default executor; a host that wants its own platform process manager
        // registers it first (TryAdd, first wins).
        services.TryAddSingleton<IProcessExecutor, SystemProcessExecutor>();
        services.TryAddSingleton<ILaunchService, LaunchService>();

        // Java Runtime Resolver
        services.Configure<JavaResolverOptions>(configuration.GetSection("JavaResolver"));
        services.AddHttpClient<IJavaRuntimeResolver, JavaRuntimeResolver>((sp, client) =>
        {
            client.Timeout = TimeSpan.FromMinutes(10);
        });

        // HttpClient for the downloader.
        //
        // The typed client is what actually carries the policy: an infinite HttpClient timeout
        // (the downloader enforces its own per-transfer budget and stall window — a socket-level
        // 100-second cut would abort a modpack halfway through), plus the named-client
        // configuration above. Resolving IDownloader through it is what makes that configuration
        // apply: building HttpDownloader straight from the container would construct a plain
        // HttpClient instead and silently reintroduce the 100-second limit.
        services.AddHttpClient<HttpDownloader>((sp, client) =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.TryAddSingleton<IDownloader>(provider => provider.GetRequiredService<HttpDownloader>());

        services.AddCache(configuration);
        services.AddPersistence(configuration);
        services.AddAuth();

        return services;
    }

    /// <summary>
    /// EF Core over PostgreSQL, with the retry and timeout policy applied to every
    /// connection. Transient failures — a failover, a dropped connection — are
    /// retried; a real error is not, so a schema mistake still surfaces at once.
    /// </summary>
    private static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        _ = configuration;

        // The connection string is resolved inside the DbContext factory, from the
        // service provider, rather than captured here.
        //
        // Reading it during registration looks equivalent and is not: at that point
        // the configuration is only half-built, so a host that contributes its own
        // configuration sources afterwards — the integration test host, a deployment
        // that rewrites the string at startup — gets a context pointed at whatever
        // appsettings.json happened to say. Deferring to the first scope means the
        // value is read from the finished configuration, and it costs one dictionary
        // lookup per context.
        // One options builder, shared by both registrations below.
        void ConfigureDbOptions(IServiceProvider provider, DbContextOptionsBuilder dbOptions)
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            var options = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>()
                ?? new DatabaseOptions();

            var connectionString = RedeNerdDbContextFactory.Resolve(configuration);

            dbOptions
                .UseNpgsql(connectionString, npgsql => npgsql
                    .EnableRetryOnFailure(options.MaxRetryCount, TimeSpan.FromSeconds(5), errorCodesToAdd: null)
                    .CommandTimeout(options.CommandTimeoutSeconds)
                    .MigrationsAssembly(typeof(RedeNerdDbContext).Assembly.FullName))

                // Detailed errors are for the developer. Sensitive data logging —
                // which would print parameter values, passwords hashes included —
                // stays off unless an environment explicitly asks for it.
                .EnableDetailedErrors()
                .EnableSensitiveDataLogging(options.EnableSensitiveDataLogging);
        }

        // A factory alongside the scoped context: the scoped one serves requests, the
        // factory serves singletons that need a context for exactly one call (the
        // network provider, the registry's health probe). Registering only the scoped
        // context would force one of those to capture it, and EF's own documentation
        // on captive dependencies is the shortest explanation of why that breaks.
        //
        // The factory is registered first, and with the same options action, on
        // purpose: both calls TryAdd `DbContextOptions<RedeNerdDbContext>`, so the
        // first one decides its lifetime. The factory is a singleton, the context is
        // scoped, and a singleton cannot take a scoped option — with the options
        // scoped, the container refuses to build as soon as scope validation is on
        // (Development, or any host that asks for it), taking the API down at
        // startup. Singleton options with a scoped context is the arrangement that
        // is valid in both directions.
        services.AddDbContextFactory<RedeNerdDbContext>(ConfigureDbOptions);
        services.AddDbContext<RedeNerdDbContext>(
            ConfigureDbOptions,
            ServiceLifetime.Scoped,
            ServiceLifetime.Singleton);

        services.AddScoped<DatabaseInitializer>();
        services.AddHealthChecks().AddDbContextCheck<RedeNerdDbContext>(
            name: "postgresql",
            failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
            tags: ["ready"]);

        return services;
    }

    /// <summary>
    /// The auth primitives. Registration is the last line of defence — the
    /// <c>Validate</c> calls make a deployment with a missing signing key fail at
    /// startup rather than at the first login attempt (§11 control 7).
    /// </summary>
    private static IServiceCollection AddAuth(this IServiceCollection services)
    {
        // Every one of these validates at startup, not at first use. A deployment
        // missing its signing key has to fail immediately and loudly; discovering it
        // on the first login request turns a configuration mistake into a 500 in
        // front of a user.
        services.AddOptions<AuthOptions>()
            .BindConfiguration(AuthOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<AuthOptions>>(new DelegateValidateOptions<AuthOptions>(AuthOptions.Validate));

        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<JwtOptions>>(new DelegateValidateOptions<JwtOptions>(JwtOptions.Validate));

        services.AddOptions<SecretProtectionOptions>()
            .BindConfiguration(SecretProtectionOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<SecretProtectionOptions>>(
            new DelegateValidateOptions<SecretProtectionOptions>(SecretProtectionOptions.Validate));

        // Stateless: no database, no per-request state. Singletons so a login does
        // not allocate an Argon2 encoder per attempt.
        services.TryAddSingleton<IAccessTokenIssuer, AccessTokenIssuer>();
        services.TryAddSingleton<IRefreshTokenIssuer, RefreshTokenIssuer>();
        services.TryAddSingleton<ILockoutPolicy, LockoutPolicy>();
        services.TryAddSingleton<TotpGenerator>();

        // Scoped, because the DbContext is. The auth service reads and writes
        // sessions, users and audit rows on every call — a singleton here would
        // both fail to resolve and, if it did, share one DbContext across every
        // concurrent request.
        services.TryAddScoped<IAuthService, AuthService>();
        services.TryAddScoped<IUserAdminService, UserAdminService>();

        return services;
    }

    private static IServiceCollection AddCache(this IServiceCollection services, IConfiguration configuration)
    {
        var redisConnection = configuration.GetConnectionString("Redis");

        if (string.IsNullOrWhiteSpace(redisConnection))
        {
            // No Redis configured: an in-process cache. Correct for a single node and
            // for the whole of local development; documented as a single-node
            // limitation rather than silently degraded.
            services.AddMemoryCache();
            return services;
        }

        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = redisConnection;
            options.InstanceName = "redenerd:";
        });

        return services;
    }
}
