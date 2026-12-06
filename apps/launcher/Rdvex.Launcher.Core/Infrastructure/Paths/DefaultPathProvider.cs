using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Instances;

namespace Rdvex.Launcher.Core.Infrastructure.Paths;

/// <summary>
/// Layout padrao derivado de <see cref="IPlatform"/>. Portatil: nao consulta SO
/// nenhum, so o adapter — por isso mora no Core e nao num adapter.
///
/// <para>
/// Dono unico do nome: <see cref="IPlatform"/> devolve o diretorio base da
/// categoria e este provider acrescenta <see cref="LauncherDirectoryName"/> uma
/// unica vez, tanto em dados quanto em cache.
/// </para>
///
/// <code>
/// &lt;ApplicationData&gt;/RdvexLauncher/
///   instances/   backups/   logs/
/// &lt;Cache&gt;/RdvexLauncher/
/// </code>
/// </summary>
public sealed class DefaultPathProvider : IPathProvider
{
    public const string LauncherDirectoryName = "RdvexLauncher";

    public DefaultPathProvider(IPlatform platform, string? rootOverride = null)
    {
        ArgumentNullException.ThrowIfNull(platform);

        if (TryNormalizeRoot(rootOverride, out var normalizedRoot))
        {
            RootDirectory = normalizedRoot;

            // Com raiz movida/portatil o cache acompanha a raiz.
            CacheDirectory = Path.Combine(RootDirectory, "cache");
        }
        else
        {
            RootDirectory = Path.Combine(
                platform.GetDirectory(PlatformDirectory.ApplicationData),
                LauncherDirectoryName);

            // Sem override o cache mora no diretorio de cache da plataforma
            // (LOCALAPPDATA/Caches/XDG_CACHE_HOME).
            CacheDirectory = Path.Combine(
                platform.GetDirectory(PlatformDirectory.Cache),
                LauncherDirectoryName);
        }
    }

    /// <summary>
    /// Override invalido (caractere proibido, caminho longo demais) nao pode
    /// derrubar o startup: sem normalizacao possivel, vale o diretorio padrao.
    /// </summary>
    private static bool TryNormalizeRoot(string? rootOverride, out string root)
    {
        root = string.Empty;
        if (string.IsNullOrWhiteSpace(rootOverride))
        {
            return false;
        }

        try
        {
            root = Path.GetFullPath(rootOverride.Trim());
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public string RootDirectory { get; }

    public string InstancesDirectory => Path.Combine(RootDirectory, InstanceLayout.InstancesDirectoryName);

    public string CacheDirectory { get; }

    public string BackupsDirectory => Path.Combine(RootDirectory, "backups");

    public string LogsDirectory => Path.Combine(RootDirectory, "logs");

    public string GetInstanceDirectory(string instanceId)
    {
        InstanceIdRule.EnsureValid(instanceId);
        return Path.Combine(InstancesDirectory, instanceId);
    }

    public string GetStagingDirectory(string instanceId)
    {
        InstanceIdRule.EnsureValid(instanceId);
        return InstanceLayout.GetStagingDirectory(InstancesDirectory, instanceId);
    }
}
