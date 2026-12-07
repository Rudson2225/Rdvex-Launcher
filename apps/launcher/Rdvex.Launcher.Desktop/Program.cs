using Avalonia;
using Avalonia.ReactiveUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Desktop.Cli;

namespace Rdvex.Launcher.Desktop;

internal sealed class Program
{
    /// <summary>
    /// Sem argumentos abre a janela; com um comando roda headless, sem tocar em
    /// Avalonia. O parser decide antes de qualquer inicializacao grafica para
    /// <c>--check-java</c> funcionar em Linux sem DISPLAY.
    /// </summary>
    public static int Main(string[] args)
    {
        if (!CliCommandParser.TryParse(args, out var command, out var error))
        {
            Console.Error.WriteLine(error);
            CliOutput.WriteUsage(Console.Error);
            return 2;
        }

        if (command.Kind == CliCommandKind.Ui)
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        return RunHeadlessAsync(command).GetAwaiter().GetResult();
    }

    // Configuração do Avalonia - não remover; usado pelo designer do Avalonia.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .UseReactiveUI()
            .AfterSetup(_ => ConfigureServices());

    private static void ConfigureServices()
    {
        var provider = LauncherServices.Build(headless: false);
        App.ServiceProvider = provider;

        // Readota JVMs que sobreviveram a um launcher anterior. Em background:
        // a janela nao espera IO de /proc nem leitura de locks para aparecer.
        _ = ReconcileOrphanedInstancesAsync(provider);
    }

    private static async Task<int> RunHeadlessAsync(CliCommand command)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += handler;
        try
        {
            using var provider = LauncherServices.Build(headless: true);

            // No terminal a reconciliacao roda antes do comando: --list-instances
            // precisa do estado real das JVMs, nao de locks antigos.
            await ReconcileOrphanedInstancesAsync(provider, cancellation.Token).ConfigureAwait(false);

            var core = provider.GetRequiredService<LauncherCore>();
            using var httpClient = LauncherServices.CreateHttpClient();
            var runner = new CliRunner(
                new LauncherCoreCommands(core),
                httpClient,
                Console.Out,
                Console.Error);

            return await runner.RunAsync(command, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Operacao cancelada.");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Erro: {exception.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static async Task ReconcileOrphanedInstancesAsync(
        IServiceProvider provider,
        CancellationToken cancellationToken = default)
    {
        var logger = provider.GetService<ILoggerFactory>()?.CreateLogger("LauncherStartup");

        try
        {
            var core = provider.GetRequiredService<LauncherCore>();
            var reconciliations = await core
                .ReconcileOrphanedInstancesAsync(cancellationToken)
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
