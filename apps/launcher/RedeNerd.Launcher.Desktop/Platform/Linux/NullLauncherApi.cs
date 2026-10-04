using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Accounts;
using RedeNerd.Launcher.Core.Abstractions.Api;
using RedeNerd.Launcher.Core.Abstractions.Downloads;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Desktop.Platform.Linux;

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
        => throw new NotImplementedException("Use o HttpDownloadManager padrão do Core via LauncherCoreOptions.Downloads = null.");

    public IDownloadTask Start(
        DownloadRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
        => throw new NotImplementedException("Use o HttpDownloadManager padrão do Core via LauncherCoreOptions.Downloads = null.");
}

/// <summary>
/// Log nulo para o Core.
/// </summary>
public sealed class NullLauncherLog : ILauncherLog
{
    public static readonly NullLauncherLog Instance = new();

    private NullLauncherLog() { }

    public void Log(
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        Exception? exception = null)
    {
    }
}
