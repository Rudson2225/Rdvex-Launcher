using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Accounts;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Abstractions.News;
using Rdvex.Launcher.Core.Abstractions.Servers;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Infrastructure.Downloads;
using Rdvex.Launcher.Core.Infrastructure.Events;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;
using Rdvex.Launcher.Core.Infrastructure.Hashing;
using Rdvex.Launcher.Core.Infrastructure.Http;
using Rdvex.Launcher.Core.Infrastructure.Instances;
using Rdvex.Launcher.Core.Infrastructure.Logging;
using Rdvex.Launcher.Core.Infrastructure.News;
using Rdvex.Launcher.Core.Infrastructure.Paths;
using Rdvex.Launcher.Core.Infrastructure.Servers;
using Rdvex.Launcher.Core.Infrastructure.Settings;
using Rdvex.Launcher.Desktop.Platform;
using Rdvex.Launcher.Desktop.Platform.Linux;
using Rdvex.Launcher.Desktop.Platform.MacOs;
using Rdvex.Launcher.Desktop.Platform.Windows;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop;

/// <summary>
/// Composicao unica do launcher, usada pela janela Avalonia e pelo modo
/// headless. O modo terminal nao pode tocar em Avalonia, mas usa exatamente os
/// mesmos adapters, log em arquivo e motor de download.
/// </summary>
internal static class LauncherServices
{
    public static ServiceProvider Build(bool headless)
    {
        var services = new ServiceCollection();

        // No terminal, log de console vai para stderr: stdout e reservado ao
        // resultado do comando (JSON, instanceId).
        services.AddLogging(builder =>
        {
            builder.AddConsole(options =>
            {
                if (headless)
                {
                    options.LogToStandardErrorThreshold = LogLevel.Trace;
                }
            });
            builder.SetMinimumLevel(LogLevel.Information);
        });

        // Platform adapters (Windows, macOS ou Linux)
        services.AddSingleton<IFileSystem, SystemFileSystem>();
        services.AddSingleton<IAccountManager, PortableAccountManager>();
        RegisterPlatformAdapters(services);

        var appSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var appSettingsJson = File.ReadAllText(appSettingsPath);
        using var appSettings = JsonDocument.Parse(appSettingsJson);
        var baseUrlFromConfig = appSettings.RootElement.GetProperty("Api").GetProperty("BaseUrl").GetString();
        var baseUrlFromEnv = Environment.GetEnvironmentVariable("RDVEX_API_URL");
        var baseUrl = string.IsNullOrEmpty(baseUrlFromEnv) ? baseUrlFromConfig : baseUrlFromEnv;
        var apiOptions = new HttpLauncherApiOptions { BaseUrl = new Uri(baseUrl!) };
        var apiHttpClient = CreateHttpClient();
        services.AddSingleton<ILauncherApi>(sp => new HttpLauncherApi(apiHttpClient, apiOptions, sp.GetRequiredService<ILauncherLog>()));

        // Core services
        services.AddSingleton<ManifestService>();
        services.AddSingleton<ILauncherEventBus, LauncherEventBus>();

        // News/servers (Sessão 7): HTTP próprio com descompressão.
        services.AddSingleton<HttpClient>(_ => LauncherHttpClient.Create());
        services.AddSingleton<ITcpPinger, TcpPinger>();
        services.AddSingleton<INewsService, ModrinthNewsService>();
        services.AddSingleton<IServerDirectoryService, McsrvstatServerDirectoryService>();

        // Preferencias em ApplicationData fixo: nao depende de IPathProvider, entao
        // o override de diretorio pode alimentar a fabrica abaixo sem ciclo.
        services.AddSingleton<ILauncherSettingsStore>(_ => new JsonLauncherSettingsStore());
        services.AddSingleton<IPathProvider>(sp =>
            new DefaultPathProvider(
                sp.GetRequiredService<IPlatform>(),
                sp.GetRequiredService<ILauncherSettingsStore>().Load().DataDirectoryOverride));

        // Sink de log em arquivo no diretório de dados do launcher, com 7 dias de retenção.
        services.AddSingleton(sp =>
            new FileLauncherLog(sp.GetRequiredService<IPathProvider>().LogsDirectory, retentionDays: 7));
        services.AddSingleton<ILauncherLog>(sp => sp.GetRequiredService<FileLauncherLog>());
        services.AddSingleton<IHashVerifier, StreamingHashVerifier>(sp =>
            new StreamingHashVerifier(sp.GetRequiredService<IFileSystem>()));
        services.AddSingleton<IDownloadManager>(sp =>
        {
            var cache = new ContentAddressedDownloadCache(
                Path.Combine(sp.GetRequiredService<IPathProvider>().CacheDirectory, "objects"),
                sp.GetRequiredService<IFileSystem>(),
                sp.GetRequiredService<IHashVerifier>(),
                sp.GetRequiredService<ILauncherLog>());
            return new HttpDownloadManager(
                apiHttpClient,
                sp.GetRequiredService<IFileSystem>(),
                sp.GetRequiredService<IHashVerifier>(),
                cache,
                null,
                sp.GetRequiredService<ILauncherLog>());
        });

        // Preferencias e mods por instancia, usados pelo modal "Editar instancia".
        services.AddSingleton<IInstanceSettingsStore, JsonInstanceSettingsStore>();
        services.AddSingleton(sp => new InstanceStore(
            sp.GetRequiredService<IPathProvider>(),
            sp.GetRequiredService<IFileSystem>(),
            sp.GetRequiredService<ManifestService>(),
            sp.GetRequiredService<ILauncherLog>()));
        services.AddSingleton<IInstanceModsService>(sp => new InstanceModsService(
            sp.GetRequiredService<InstanceStore>(),
            sp.GetRequiredService<IFileSystem>(),
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<ILauncherLog>()));

        // LauncherCore - singleton
        services.AddSingleton<LauncherCore>(sp =>
        {
            var options = new LauncherCoreOptions
            {
                Platform = sp.GetRequiredService<IPlatform>(),
                FileSystem = sp.GetRequiredService<IFileSystem>(),
                HashVerifier = sp.GetRequiredService<IHashVerifier>(),
                Log = new RedactingLauncherLog(sp.GetRequiredService<ILauncherLog>()),
                EventBus = sp.GetRequiredService<ILauncherEventBus>(),
                PathProvider = sp.GetRequiredService<IPathProvider>(),
                Downloads = sp.GetRequiredService<IDownloadManager>(),
                JavaManager = sp.GetRequiredService<IJavaManager>(),
                AccountManager = sp.GetRequiredService<IAccountManager>(),
                Api = sp.GetRequiredService<ILauncherApi>(),
                ProcessManager = sp.GetRequiredService<IProcessManager>(),
            };
            return new LauncherCore(options);
        });

        if (!headless)
        {
            services.AddTransient<MainWindowViewModel>();
        }

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// HttpClient do host. O motor de download tem prazos proprios; um timeout
    /// do HttpClient cortaria arquivo grande no meio mascarando erro de prazo.
    /// </summary>
    public static HttpClient CreateHttpClient() => new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Registra os adapters do SO atual. Os instaladores do CI (win-x64, osx-arm64,
    /// linux-x64) compartilham o mesmo binário: escolher aqui evita que um launcher
    /// Windows/macOS suba com paths ou process manager de Linux.
    /// </summary>
    private static void RegisterPlatformAdapters(IServiceCollection services)
    {
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<IPlatform, WindowsPlatform>();
            services.AddSingleton<IJavaManager, WindowsJavaManager>();
            services.AddSingleton<IProcessManager, WindowsProcessManager>();
        }
        else if (OperatingSystem.IsMacOS())
        {
            services.AddSingleton<IPlatform, MacPlatform>();
            services.AddSingleton<IJavaManager, MacJavaManager>();
            services.AddSingleton<IProcessManager, MacProcessManager>();
        }
        else if (OperatingSystem.IsLinux())
        {
            services.AddSingleton<IPlatform, LinuxPlatform>();
            services.AddSingleton<IJavaManager, LinuxJavaManager>();
            services.AddSingleton<IProcessManager, LinuxProcessManager>();
        }
        else
        {
            throw new NotSupportedException(
                $"Plataforma não suportada: {RuntimeInformation.OSDescription}. " +
                "O launcher desktop suporta Windows, macOS e Linux.");
        }
    }
}
