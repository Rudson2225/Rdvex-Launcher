using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Accounts;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação nula de <see cref="ILauncherApi"/> - catálogo não disponível sem backend.
/// </summary>
public sealed class NullLauncherApi : ILauncherApi
{
    public Task<CataloguePage<ModpackSummary>> SearchModpacksAsync(ModpackSearchQuery query, CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de catálogo não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });

    public Task<ModpackDetail?> GetModpackAsync(string modpackId, CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de catálogo não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });

    public Task<IReadOnlyList<ModpackVersionSummary>> GetVersionsAsync(string modpackId, CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de catálogo não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });

    public Task<LauncherManifest> GetManifestAsync(string modpackId, string versionId, CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de catálogo não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });

    public Task<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de notícias não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });

    public Task<IReadOnlyList<GameServerInfo>> GetServersAsync(CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de servidores não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });

    public Task<IReadOnlyList<CommunityLink>> GetCommunityLinksAsync(CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Backend de comunidade não implementado.", new Dictionary<string, string> { ["adapter"] = "ILauncherApi" });
}

/// <summary>
/// Implementação nula de <see cref="IMicrosoftAuthProvider"/> - OAuth não implementado.
/// </summary>
public sealed class NullMicrosoftAuthProvider : IMicrosoftAuthProvider
{
    public Task<AccountProfile> AuthorizeAsync(CancellationToken cancellationToken = default)
        => throw new NotSupportedException("OAuth Microsoft (PKCE) não implementado nesta fase.");

    public Task<bool> IsSessionValidAsync(string profileId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("OAuth Microsoft (PKCE) não implementado nesta fase.");
}

/// <summary>
/// DownloadManager nulo - usa o padrão do Core (HttpDownloadManager).
/// </summary>
public sealed class NullDownloadManager : IDownloadManager
{
    public Task<DownloadBatchResult> DownloadAsync(
        DownloadBatchRequest request,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken cancellationToken)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Download em lote não implementado neste adapter.", new Dictionary<string, string> { ["adapter"] = "IDownloadManager" });

    public IDownloadTask Start(
        DownloadRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
        => throw new LauncherException(LauncherErrorCode.PlatformUnsupported, "Download isolado não implementado neste adapter.", new Dictionary<string, string> { ["adapter"] = "IDownloadManager" });
}
