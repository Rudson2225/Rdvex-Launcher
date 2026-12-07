namespace Rdvex.Launcher.Core.Abstractions.Servers;

/// <summary>
/// Mede latencia de rede por conexao TCP. Nao usa tempo de resposta HTTP: CDN
/// e cache mascaram a distancia real ate o servidor de jogo.
/// </summary>
public interface ITcpPinger
{
    /// <param name="host">Host ou IP resolvido.</param>
    /// <param name="port">Porta TCP do servidor.</param>
    /// <param name="cancellationToken">Cancelamento do chamador.</param>
    /// <returns>Mediana de 3 amostras em milissegundos, ou nulo se nenhuma respondeu.</returns>
    Task<int?> MeasureAsync(string host, int port, CancellationToken cancellationToken);
}
