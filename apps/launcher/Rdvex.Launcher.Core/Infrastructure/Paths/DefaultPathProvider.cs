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

        var overridden = !string.IsNullOrWhiteSpace(rootOverride);
        RootDirectory = overridden
            ? rootOverride!
            : Path.Combine(platform.GetDirectory(PlatformDirectory.ApplicationData), LauncherDirectoryName);

        // Com raiz movida/portatil o cache acompanha a raiz; sem override ele mora
        // no diretorio de cache da plataforma (LOCALAPPDATA/Caches/XDG_CACHE_HOME).
        CacheDirectory = overridden
            ? Path.Combine(RootDirectory, "cache")
            : Path.Combine(platform.GetDirectory(PlatformDirectory.Cache), LauncherDirectoryName);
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
