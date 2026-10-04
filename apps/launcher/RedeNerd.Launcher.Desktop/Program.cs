using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.ReactiveUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RedeNerd.Launcher.Core.Api;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Accounts;
using RedeNerd.Launcher.Core.Abstractions.Api;
using RedeNerd.Launcher.Core.Abstractions.Downloads;
using RedeNerd.Launcher.Core.Infrastructure.Downloads;
using RedeNerd.Launcher.Core.Infrastructure.Events;
using RedeNerd.Launcher.Core.Infrastructure.FileSystem;
using RedeNerd.Launcher.Core.Infrastructure.Hashing;
using RedeNerd.Launcher.Core.Infrastructure.Logging;
using RedeNerd.Launcher.Core.Infrastructure.Paths;
using RedeNerd.Launcher.Desktop.Platform.Linux;
using RedeNerd.Launcher.Desktop.ViewModels;

namespace RedeNerd.Launcher.Desktop;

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

        // Platform adapters (Linux)
        services.AddSingleton<IPlatform, LinuxPlatform>();
        services.AddSingleton<IFileSystem, LinuxFileSystem>();
        services.AddSingleton<IJavaManager, LinuxJavaManager>();
        services.AddSingleton<IAccountManager, LinuxAccountManager>();
        services.AddSingleton<IProcessManager, LinuxProcessManager>();

        // Null adapters para funcionalidades não implementadas
        services.AddSingleton<ILauncherApi, NullLauncherApi>();
        services.AddSingleton<IDownloadManager, NullDownloadManager>();
        services.AddSingleton<ILauncherLog, RedeNerd.Launcher.Desktop.Platform.Linux.NullLauncherLog>();

        // Core services
        services.AddSingleton<ILauncherEventBus, LauncherEventBus>();
        services.AddSingleton<IPathProvider>(sp =>
            new DefaultPathProvider(sp.GetRequiredService<IPlatform>()));
        services.AddSingleton<IHashVerifier, StreamingHashVerifier>(sp =>
            new StreamingHashVerifier(sp.GetRequiredService<IFileSystem>()));
        services.AddSingleton<IDownloadManager>(sp =>
        {
            var httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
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
                // ProcessManager = sp.GetRequiredService<IProcessManager>(),
            };
            return new LauncherCore(options);
        });

        // ViewModels
        services.AddTransient<MainWindowViewModel>();

        // Registrar no container do Avalonia
        var provider = services.BuildServiceProvider();
        App.ServiceProvider = provider;
    }
}
