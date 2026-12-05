using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Java;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

/// <summary>
/// Estado em execucao por instancia: parada sem lock, rodando apos launch,
/// lock de PID morto limpo pela reconciliacao, parada idempotente e id invalido.
/// </summary>
public sealed class InstanceRuntimeStatusTests : IDisposable
{
    private const string JavaPath = "/opt/rdvex/java/bin/java";

    private readonly TestWorkspace _workspace = new();
    private readonly FakeProcessManager _processes = new();
    private readonly RecordingLauncherLog _log = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Instancia_sem_lock_esta_parada()
    {
        using var service = CreateService();
        CreateInstance("alpha");

        var status = await service.GetStatusAsync("alpha", TestToken);

        status.InstanceId.Should().Be("alpha");
        status.IsRunning.Should().BeFalse();
        status.ProcessId.Should().BeNull();
        status.StartedAtUtc.Should().BeNull();

        // Id valido sem diretorio nenhum tambem e "parada", nao erro.
        (await service.GetStatusAsync("fantasma", TestToken)).IsRunning.Should().BeFalse();
        _processes.StartCount.Should().Be(0);
    }

    [Fact]
    public async Task Launch_fica_running_e_Stop_mata_remove_lock_e_e_idempotente()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");

        var launch = await service.LaunchAsync(Context("alpha"), TestToken);
        launch.Success.Should().BeTrue();

        var status = await service.GetStatusAsync("alpha", TestToken);
        status.IsRunning.Should().BeTrue();
        status.ProcessId.Should().Be(checked((int)launch.ProcessId!.Value));
        status.StartedAtUtc.Should().NotBeNull();

        (await service.StopAsync("alpha", TestToken)).Should().BeTrue();

        _processes.HasAlive(status.ProcessId!.Value).Should().BeFalse();
        _processes.KillCount.Should().Be(1);
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeFalse("parar o jogo remove a prova de execucao");

        (await service.StopAsync("alpha", TestToken)).Should().BeFalse("parar de novo nao e erro");
        _processes.KillCount.Should().Be(1, "a segunda chamada nao pode matar nada");
        (await service.GetStatusAsync("alpha", TestToken)).IsRunning.Should().BeFalse();
    }

    [Fact]
    public async Task Lock_de_pid_morto_aparece_parado_e_lock_e_removido()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        await WriteLockAsync(directory, 7002, DateTimeOffset.UtcNow.AddMinutes(-1));

        var status = await service.GetStatusAsync("alpha", TestToken);

        status.IsRunning.Should().BeFalse();
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeFalse();
        service.RunningInstances.Should().BeEmpty();
        _processes.StartCount.Should().Be(0);
        _processes.KillCount.Should().Be(0);
    }

    [Fact]
    public async Task Id_invalido_lanca_LauncherException()
    {
        using var service = CreateService();

        var status = () => service.GetStatusAsync("../escape", TestToken);
        var stop = () => service.StopAsync("../escape", TestToken);

        (await status.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.InvalidState);
        (await stop.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.InvalidState);
    }

    [Fact]
    public async Task Fachada_lista_status_na_ordem_das_instancias_e_parar_parada_e_falso()
    {
        await _workspace.Store.SaveAsync(
            _workspace.Paths.GetInstanceDirectory("beta"),
            TestData.Manifest("beta") with { InstanceName = "Beta" },
            TestToken);
        await _workspace.Store.SaveAsync(
            _workspace.Paths.GetInstanceDirectory("alpha"),
            TestData.Manifest("alpha") with { InstanceName = "Alpha" },
            TestToken);

        using var core = CreateCore();

        var statuses = await core.GetRuntimeStatusesAsync(TestToken);

        statuses.Select(status => status.InstanceId).Should().ContainInOrder("alpha", "beta");
        statuses.Should().OnlyContain(status => !status.IsRunning);
        (await core.StopInstanceAsync("alpha", TestToken)).Should().BeFalse();

        using var bare = CreateCore(includeLaunch: false);
        var list = () => bare.GetRuntimeStatusesAsync(TestToken);
        var stop = () => bare.StopInstanceAsync("alpha", TestToken);

        (await list.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.PlatformUnsupported);
        (await stop.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.PlatformUnsupported);
    }

    private LaunchService CreateService() =>
        new(
            _workspace.Paths,
            _workspace.FileSystem,
            new JavaRuntimeSelector(new StubJavaManager(JavaPath)),
            _processes,
            _log);

    private LauncherCore CreateCore(bool includeLaunch = true) =>
        new(
            new LauncherCoreOptions
            {
                PathProvider = _workspace.Paths,
                FileSystem = _workspace.FileSystem,
                Downloads = _workspace.Downloads,
                JavaManager = includeLaunch ? new StubJavaManager(JavaPath) : null,
                ProcessManager = includeLaunch ? _processes : null,
            });

    private string CreateInstance(string instanceId)
    {
        var directory = _workspace.Paths.GetInstanceDirectory(instanceId);
        _workspace.FileSystem.CreateDirectory(directory);
        return directory;
    }

    private async Task WriteLockAsync(string directory, int processId, DateTimeOffset startedAt)
    {
        var snapshot = new InstanceLock
        {
            Pid = processId,
            InstanceId = Path.GetFileName(directory),
            StartedAtUtc = startedAt,
            ExecutablePath = JavaPath,
        };

        await InstanceLockFile.WriteAsync(_workspace.FileSystem, directory, snapshot, TestToken);
    }

    private static InstanceLaunchContext Context(string instanceId) =>
        new()
        {
            InstanceId = instanceId,
            InstanceName = "Instancia de teste",
            Manifest = new LauncherManifest
            {
                InstanceId = instanceId,
                InstanceName = "Instancia de teste",
                MinecraftVersion = "1.20.1",
            },
        };

    private sealed class StubJavaManager(string executablePath) : IJavaManager
    {
        private readonly JavaRuntime _runtime = new()
        {
            Id = "test-java",
            ExecutablePath = executablePath,
            VersionString = "test",
            MajorVersion = 17,
        };

        public Task<IReadOnlyList<JavaRuntime>> DetectRuntimesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JavaRuntime>>([_runtime]);

        public Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken) =>
            Task.FromResult<JavaRuntime?>(_runtime);
    }
}
