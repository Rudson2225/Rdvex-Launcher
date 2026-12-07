namespace Rdvex.Launcher.Core.Abstractions.Instances;

/// <summary>
/// Gerenciamento dos mods de uma instancia em <c>.minecraft/mods/</c>.
///
/// <para>
/// Desabilitar e um rename (<c>.jar</c> ↔ <c>.jar.disabled</c>), nao uma
/// exclusao: o arquivo continua no disco e volta com o mesmo conteudo. Mods
/// declarados no manifest sao somente leitura por este contrato, porque
/// verify/repair os restaurariam.
/// </para>
/// </summary>
public interface IInstanceModsService
{
    /// <summary>Lista <c>*.jar</c> e <c>*.jar.disabled</c>, sem entrar em subpastas.</summary>
    Task<IReadOnlyList<InstanceMod>> ListAsync(
        string instanceId,
        CancellationToken cancellationToken = default);

    /// <summary>Alterna habilitado/desabilitado por rename. Recusa mod gerenciado e colisao.</summary>
    Task ToggleAsync(
        string instanceId,
        string fileName,
        CancellationToken cancellationToken = default);

    /// <summary>Apaga o arquivo. Recusa mod gerenciado.</summary>
    Task RemoveAsync(
        string instanceId,
        string fileName,
        CancellationToken cancellationToken = default);

    /// <summary>Copia um <c>.jar</c> local para os mods com nome unico, sem sobrescrever.</summary>
    Task<InstanceMod> AddFromFileAsync(
        string instanceId,
        string sourcePath,
        CancellationToken cancellationToken = default);

    /// <summary>Baixa um <c>.jar</c> de URL http/https para os mods com nome unico.</summary>
    Task<InstanceMod> AddFromUrlAsync(
        string instanceId,
        string url,
        CancellationToken cancellationToken = default);
}
