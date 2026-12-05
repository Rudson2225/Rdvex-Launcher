using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.ReactiveUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Accounts;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Infrastructure.Downloads;
using Rdvex.Launcher.Core.Infrastructure.Events;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;
using Rdvex.Launcher.Core.Infrastructure.Hashing;
using Rdvex.Launcher.Core.Infrastructure.Logging;
using Rdvex.Launcher.Core.Infrastructure.Paths;
using Rdvex.Launcher.Desktop.Platform;
using Rdvex.Launcher.Desktop.Platform.Linux;
using Rdvex.Launcher.Desktop.Platform.MacOs;
using Rdvex.Launcher.Desktop.Platform.Windows;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop;

internal sealed class Program
{
    // Inicialização padrão do Avalonia - não modificar; usado pelo designer do Avalonia.
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Configuração do Avalonia - não remover; usado pelo designer do Avalonia.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace()
            .UseReactiveUI()
            .AfterSetup(_ => ConfigureServices());

    private static void ConfigureServices()
    {
        var services = new ServiceCollection();

        // Logging
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.SetMinimumLevel(LogLevel.Information);
        });

        // Platform adapters (Windows, macOS ou Linux)
        services.AddSingleton<IFileSystem, SystemFileSystem>();
        services.AddSingleton<IAccountManager, PortableAccountManager>();
        RegisterPlatformAdapters(services);

        // Null adapters para funcionalidades não implementadas
        var appSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var appSettingsJson = File.ReadAllText(appSettingsPath);
        var appSettings = JsonDocument.Parse(appSettingsJson).RootElement;
        var baseUrlFromConfig = appSettings.GetProperty("Api").GetProperty("BaseUrl").GetString();
        var baseUrlFromEnv = Environment.GetEnvironmentVariable("RDVEX_API_URL");
        var baseUrl = string.IsNullOrEmpty(baseUrlFromEnv) ? baseUrlFromConfig : baseUrlFromEnv;
        var apiOptions = new HttpLauncherApiOptions { BaseUrl = new Uri(baseUrl!) };
        var httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        services.AddSingleton<ILauncherApi>(sp => new HttpLauncherApi(httpClient, apiOptions, sp.GetRequiredService<ILauncherLog>()));

        // Core services
        services.AddSingleton<ILauncherEventBus, LauncherEventBus>();
        services.AddSingleton<IPathProvider>(sp =>
            new DefaultPathProvider(sp.GetRequiredService<IPlatform>()));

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
                httpClient,
                sp.GetRequiredService<IFileSystem>(),
                sp.GetRequiredService<IHashVerifier>(),
                cache,
                null,
                sp.GetRequiredService<ILauncherLog>());
        });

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

        // ViewModels
        services.AddTransient<MainWindowViewModel>();

        // Registrar no container do Avalonia
        var provider = services.BuildServiceProvider();
        App.ServiceProvider = provider;

        // Readota JVMs que sobreviveram a um launcher anterior. Em background:
        // a janela nao espera IO de /proc nem leitura de locks para aparecer.
        _ = ReconcileOrphanedInstancesAsync(provider);
    }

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

    private static async Task ReconcileOrphanedInstancesAsync(IServiceProvider provider)
    {
        var logger = provider.GetService<ILoggerFactory>()?.CreateLogger("LauncherStartup");

        try
        {
            var core = provider.GetRequiredService<LauncherCore>();
            var reconciliations = await core
                .ReconcileOrphanedInstancesAsync(CancellationToken.None)
                .ConfigureAwait(false);

            if (reconciliations.Count == 0)
            {
                return;
            }

            var running = reconciliations.Count(static item => item.State == InstanceReconciliationState.Running);
            logger?.LogInformation(
                "Reconciliacao de instancias: {Running} readotada(s), {Other} lock(s) removido(s)/ignorado(s).",
                running,
                reconciliations.Count - running);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Falha ao reconciliar instancias orfas no startup.");
        }
    }
}
