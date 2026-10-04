namespace RedeNerd.Launcher.Core.Abstractions;

public enum OperatingSystemKind
{
    Unknown = 0,
    Windows = 1,
    Linux = 2,
    MacOs = 3,
    Android = 4,
    Ios = 5,
}

public enum ArchitectureKind
{
    Unknown = 0,
    X64 = 1,
    X86 = 2,
    Arm64 = 3,
    Arm = 4,
}

/// <summary>
/// Recursos que a plataforma oferece hoje. O Core pergunta; nunca assume e nunca
/// faz <c>if (windows)</c> no proprio fluxo.
/// </summary>
[Flags]
public enum PlatformCapability
{
    None = 0,

    /// <summary>Consegue criar processos (necessario para rodar o Minecraft e para detectar Java por CLI).</summary>
    ProcessExecution = 1,

    /// <summary>Consegue abrir link/navegador externo (login Microsoft, suporte).</summary>
    ExternalLinks = 2,

    /// <summary>Consegue escutar loopback — usado pelo fluxo OAuth com redirect local.</summary>
    OAuthLoopback = 4,

    /// <summary>Arquivo pode ser ligado por referencia (hard link) ao cache.</summary>
    HardLinks = 8,

    /// <summary>Caminhos do sistema de arquivos distinguem maiusculas de minusculas.</summary>
    CaseSensitivePaths = 16,
}

public enum PlatformDirectory
{
    /// <summary>Dados persistentes do launcher (instancias, configuracao).</summary>
    ApplicationData = 0,

    /// <summary>Dados que podem ser regenerados (cache de download).</summary>
    Cache = 1,

    /// <summary>Temporario do sistema.</summary>
    Temporary = 2,
}

/// <summary>
/// Identidade e capacidades da plataforma onde o Core esta rodando. Implementado
/// pelo adapter de cada SO — o Core nunca consulta <c>RuntimeInformation</c> ou
/// variavel de ambiente diretamente.
/// </summary>
public interface IPlatform
{
    OperatingSystemKind OperatingSystem { get; }

    ArchitectureKind Architecture { get; }

    bool HasCapability(PlatformCapability capability);

    /// <summary>Diretorio base da plataforma para a categoria pedida.</summary>
    string GetDirectory(PlatformDirectory directory);

    /// <summary>Versao do SO quando a plataforma souber informar; usado em diagnostico.</summary>
    string? OperatingSystemVersion { get; }
}
