using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Desktop.Cli;

/// <summary>
/// Operacoes do Core que o CLI consome. Interface minima para testar o runner
/// sem montar a fachada <c>LauncherCore</c> (que e sealed) nem tocar em disco.
/// </summary>
internal interface ILauncherCommands
{
    Task<IReadOnlyList<JavaRuntime>> ListJavaRuntimesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<LauncherManifest>> ListInstancesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<InstanceRuntimeStatus>> GetRuntimeStatusesAsync(CancellationToken cancellationToken);

    Task<LauncherManifest?> FindInstanceAsync(string instanceId, CancellationToken cancellationToken);

    Task<LauncherManifest> InstallAsync(
        InstallRequest request,
        IProgress<InstallProgressEvent>? progress,
        CancellationToken cancellationToken);

    Task<InstanceLaunchResult> LaunchAsync(
        InstanceLaunchContext context,
        CancellationToken cancellationToken);
}

internal sealed class LauncherCoreCommands : ILauncherCommands
{
    private readonly LauncherCore _core;

    public LauncherCoreCommands(LauncherCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
    }

    public Task<IReadOnlyList<JavaRuntime>> ListJavaRuntimesAsync(CancellationToken cancellationToken) =>
        _core.ListJavaRuntimesAsync(cancellationToken);

    public Task<IReadOnlyList<LauncherManifest>> ListInstancesAsync(CancellationToken cancellationToken) =>
        _core.ListInstancesAsync(cancellationToken);

    public Task<IReadOnlyList<InstanceRuntimeStatus>> GetRuntimeStatusesAsync(CancellationToken cancellationToken) =>
        _core.GetRuntimeStatusesAsync(cancellationToken);

    public Task<LauncherManifest?> FindInstanceAsync(string instanceId, CancellationToken cancellationToken) =>
        _core.FindInstanceAsync(instanceId, cancellationToken);

    public Task<LauncherManifest> InstallAsync(
        InstallRequest request,
        IProgress<InstallProgressEvent>? progress,
        CancellationToken cancellationToken) =>
        _core.InstallAsync(request, progress, cancellationToken);

    public Task<InstanceLaunchResult> LaunchAsync(
        InstanceLaunchContext context,
        CancellationToken cancellationToken) =>
        _core.LaunchAsync(context, cancellationToken);
}
