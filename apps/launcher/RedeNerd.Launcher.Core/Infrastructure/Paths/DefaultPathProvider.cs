using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Instances;

namespace RedeNerd.Launcher.Core.Infrastructure.Paths;

/// <summary>
/// Layout padrao derivado de <see cref="IPlatform"/>. Portatil: nao consulta SO
/// nenhum, so o adapter — por isso mora no Core e nao num adapter.
///
/// <code>
/// &lt;ApplicationData&gt;/RedeNerdLauncher/
///   instances/   backups/   cache/   logs/
/// </code>
/// </summary>
public sealed class DefaultPathProvider : IPathProvider
{
    public const string LauncherDirectoryName = "RedeNerdLauncher";

    private readonly IPlatform _platform;

    public DefaultPathProvider(IPlatform platform, string? rootOverride = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        _platform = platform;

        RootDirectory = string.IsNullOrWhiteSpace(rootOverride)
            ? Path.Combine(platform.GetDirectory(PlatformDirectory.ApplicationData), LauncherDirectoryName)
            : rootOverride;
    }

    public string RootDirectory { get; }

    public string InstancesDirectory => Path.Combine(RootDirectory, InstanceLayout.InstancesDirectoryName);

    public string CacheDirectory => Path.Combine(RootDirectory, "cache");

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
