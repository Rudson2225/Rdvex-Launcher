namespace Rdvex.Launcher.Core.Abstractions.Settings;

/// <summary>
/// Preferencias persistidas do launcher. Os valores iniciais sao o padrao de
/// uma instalacao nova; o store nunca devolve memoria invalida.
/// </summary>
public sealed record LauncherSettings
{
    public const int DefaultMinMemoryMb = 1024;
    public const int DefaultMaxMemoryMb = 4096;

    public int MinMemoryMb { get; init; } = DefaultMinMemoryMb;

    public int MaxMemoryMb { get; init; } = DefaultMaxMemoryMb;

    /// <summary>Raiz de dados customizada; nulo usa o diretorio da plataforma.</summary>
    public string? DataDirectoryOverride { get; init; }

    /// <summary>Executavel Java fixo; nulo deixa a selecao automatica.</summary>
    public string? JavaExecutableOverride { get; init; }
}
