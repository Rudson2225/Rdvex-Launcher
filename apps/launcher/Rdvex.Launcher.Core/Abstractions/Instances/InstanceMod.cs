namespace Rdvex.Launcher.Core.Abstractions.Instances;

/// <summary>
/// Um arquivo <c>.jar</c> presente em <c>.minecraft/mods/</c>.
///
/// <para>
/// A versao e desconhecida de proposito: ler metadados de dentro do JAR exigiria
/// abrir e interpretar cada mod, e um arquivo corrompido nao pode derrubar a
/// lista. O nome exibido mantem o <c>.jar</c> e so remove o marcador
/// <c>.disabled</c>.
/// </para>
/// </summary>
public sealed record InstanceMod
{
    /// <summary>Nome exibido: nome do arquivo sem o sufixo <c>.disabled</c>.</summary>
    public required string Name { get; init; }

    /// <summary>Nome real no disco (<c>mod.jar</c> ou <c>mod.jar.disabled</c>).</summary>
    public required string FileName { get; init; }

    public required bool Enabled { get; init; }

    /// <summary>Nulo: a versao nao e lida do JAR.</summary>
    public string? Version { get; init; }

    /// <summary>
    /// Verdadeiro quando o caminho aparece em <c>LauncherManifest.Files</c>.
    /// Arquivo gerenciado e restaurado por verify/repair: desabilitar ou apagar
    /// pela UI seria desfeito na proxima verificacao.
    /// </summary>
    public required bool IsManaged { get; init; }
}
