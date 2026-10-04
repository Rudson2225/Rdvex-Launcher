using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Core.Abstractions.Api;

/// <summary>
/// Contrato do Core com o backend.
///
/// <para>
/// O Core nao conhece controllers ASP.NET, rotas nem DTOs de MVC: ele consome
/// estes contratos. O adapter HTTP (camada de bindings) traduz resposta HTTP
/// para estes registros — e e o unico lugar que sabe o formato da rota.
/// </para>
/// <para>
/// <b>Dependencia registrada (docs/ARCHITECTURE-LAUNCHER.md §7):</b> o backend
/// hoje expõe apenas <c>/api/auth</c>, <c>/api/users</c>, <c>/api/providers</c> e
/// <c>/api/admin</c>. Catalogo, versoes, manifests, noticias, servidores e
/// comunidade ainda nao tem endpoint publico — enquanto isso nao existir, o
/// Core opera com manifest entregue pelo chamador e este contrato fica sem
/// implementacao (nada de rota inventada).
/// </para>
/// </summary>
public interface ILauncherApi
{
    Task<CataloguePage<ModpackSummary>> SearchModpacksAsync(ModpackSearchQuery query, CancellationToken cancellationToken);

    Task<ModpackDetail?> GetModpackAsync(string modpackId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ModpackVersionSummary>> GetVersionsAsync(string modpackId, CancellationToken cancellationToken);

    /// <summary>Manifest deterministico da versao escolhida — mesma forma gravada em instance.json.</summary>
    Task<LauncherManifest> GetManifestAsync(string modpackId, string versionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<GameServerInfo>> GetServersAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<CommunityLink>> GetCommunityLinksAsync(CancellationToken cancellationToken);
}
