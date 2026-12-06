using System.Reflection;

namespace Rdvex.Launcher.Desktop.Cli;

internal static class CliOutput
{
    public static void WriteUsage(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine("Uso: rdvex [comando]");
        writer.WriteLine();
        writer.WriteLine("Sem argumentos abre a interface grafica.");
        writer.WriteLine();
        writer.WriteLine("Comandos:");
        writer.WriteLine("  --check-java              Detecta os Java instalados.");
        writer.WriteLine("  --list-instances          Lista as instancias em JSON.");
        writer.WriteLine("  --install <url|arquivo>   Instala um manifest JSON ou um .mrpack.");
        writer.WriteLine("  --launch <instance-id>    Inicia uma instancia instalada.");
        writer.WriteLine("  --help                    Mostra esta ajuda.");
        writer.WriteLine("  --version                 Mostra a versao.");
    }

    public static string Version
    {
        get
        {
            var assembly = typeof(CliOutput).Assembly;
            return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString(3)
                ?? "desconhecida";
        }
    }
}
