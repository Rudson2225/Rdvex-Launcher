namespace Rdvex.Launcher.Core.Abstractions.Servers;

/// <summary>
/// Lista de servidores conhecidos e seus status. A UI so conhece este
/// contrato; a fonte (mcsrvstat) e o cache local ficam na implementacao.
/// </summary>
public interface IServerDirectoryService
{
    /// <param name="forceRefresh">Ignora o cache fresco e consulta a fonte.</param>
    /// <param name="cancellationToken">Cancelamento do chamador.</param>
    /// <returns>
    /// Um item por servidor curado. Falha individual vira servidor offline e
    /// nao derruba a lista; sem cache e sem rede a lista volta vazia.
    /// </returns>
    Task<IReadOnlyList<ServerStatus>> GetServersAsync(bool forceRefresh, CancellationToken cancellationToken);
}
