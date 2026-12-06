namespace Rdvex.Launcher.Desktop.Cli;

internal enum CliCommandKind
{
    Ui,
    Help,
    Version,
    CheckJava,
    ListInstances,
    Install,
    Launch,
}

internal sealed record CliCommand
{
    public CliCommandKind Kind { get; init; } = CliCommandKind.Ui;

    /// <summary>Valor de --install (url/arquivo) ou --launch (instance-id).</summary>
    public string? Argument { get; init; }
}

/// <summary>
/// Parser puro dos argumentos: nao constroi servicos, nao escreve em console e
/// nao toca em Avalonia. Sem argumentos o resultado e <see cref="CliCommandKind.Ui"/>,
/// que e o unico caminho que inicializa a interface grafica.
/// </summary>
internal static class CliCommandParser
{
    public static bool TryParse(string[] args, out CliCommand command, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);

        command = new CliCommand();
        error = null;

        if (args.Length == 0)
        {
            return true;
        }

        switch (args[0])
        {
            case "--help":
            case "-h":
                return Single(args, CliCommandKind.Help, out command, out error);

            case "--version":
                return Single(args, CliCommandKind.Version, out command, out error);

            case "--check-java":
                return Single(args, CliCommandKind.CheckJava, out command, out error);

            case "--list-instances":
                return Single(args, CliCommandKind.ListInstances, out command, out error);

            case "--install":
                return WithArgument(args, CliCommandKind.Install, out command, out error);

            case "--launch":
                return WithArgument(args, CliCommandKind.Launch, out command, out error);

            default:
                error = $"Opcao desconhecida: '{args[0]}'.";
                return false;
        }
    }

    private static bool Single(
        string[] args,
        CliCommandKind kind,
        out CliCommand command,
        out string? error)
    {
        command = new CliCommand { Kind = kind };
        error = null;

        if (args.Length > 1)
        {
            error = $"Argumento inesperado para {args[0]}: '{args[1]}'.";
            return false;
        }

        return true;
    }

    private static bool WithArgument(
        string[] args,
        CliCommandKind kind,
        out CliCommand command,
        out string? error)
    {
        command = new CliCommand { Kind = kind };
        error = null;

        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            error = $"Falta o argumento de {args[0]}.";
            return false;
        }

        if (args.Length > 2)
        {
            error = $"Argumento inesperado para {args[0]}: '{args[2]}'.";
            return false;
        }

        command = new CliCommand { Kind = kind, Argument = args[1].Trim() };
        return true;
    }
}
