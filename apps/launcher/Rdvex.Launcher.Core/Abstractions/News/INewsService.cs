using Rdvex.Launcher.Core.Abstractions.Api;

namespace Rdvex.Launcher.Core.Abstractions.News;

/// <summary>
/// Noticias do launcher. A UI so conhece este contrato; a origem (RSS do
/// Modrinth) e o cache local ficam na implementacao.
/// </summary>
public interface INewsService
{
    /// <param name="forceRefresh">Ignora o cache fresco e busca a fonte.</param>
    /// <param name="cancellationToken">Cancelamento do chamador.</param>
    /// <returns>
    /// Lista vazia quando nao ha cache e a rede falha; a falha nao derruba a
    /// UI. Cancelamento do chamador continua propagando.
    /// </returns>
    Task<IReadOnlyList<NewsItem>> GetNewsAsync(bool forceRefresh, CancellationToken cancellationToken);
}
