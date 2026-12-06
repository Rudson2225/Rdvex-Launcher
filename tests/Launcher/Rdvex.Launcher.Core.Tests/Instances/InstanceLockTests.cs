using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Java;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

/// <summary>
/// PID lock: escrita no lancamento, readocao sem reiniciar a JVM, limpeza de
/// PID morto/corrompido e recusa de PID reciclado.
/// </summary>
public sealed class InstanceLockTests : IDisposable
{
    private const string JavaPath = "/opt/rdvex/java/bin/java";

    private readonly TestWorkspace _workspace = new();
    private readonly FakeProcessManager _processes = new();
    private readonly RecordingLauncherLog _log = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Launch_escreve_instance_lock_com_pid_e_metadados()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");

        var result = await service.LaunchAsync(Context("alpha"), TestToken);

        result.Success.Should().BeTrue();
        result.ProcessId.Should().Be(4242);

        var lockPath = InstanceLayout.GetLockPath(directory);
        File.Exists(lockPath).Should().BeTrue("o lancamento precisa deixar o lock para o proximo launcher");

        var raw = await File.ReadAllTextAsync(lockPath, TestToken);
        raw.Should().Contain("\"schemaVersion\"");
        raw.Should().Contain("\"pid\"");
        raw.Should().Contain("\"instanceId\"");
        raw.Should().Contain("\"startedAtUtc\"");
        raw.Should().Contain("\"executablePath\"");

        var snapshot = await InstanceLockFile.ReadAsync(_workspace.FileSystem, directory, TestToken);
        snapshot.Should().NotBeNull();
        snapshot!.SchemaVersion.Should().Be(InstanceLock.CurrentSchemaVersion);
        snapshot.Pid.Should().Be(4242);
        snapshot.InstanceId.Should().Be("alpha");
        snapshot.ExecutablePath.Should().Be(JavaPath);
        snapshot.StartedAtUtc.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task Reconcile_pid_vivo_readota_sem_iniciar_processo()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-5);

        _processes.AddAlive(7001, "java", startedAt);
        await WriteLockAsync(directory, 7001, startedAt);

        var report = await service.ReconcileOrphanedInstancesAsync(TestToken);

        report.Should().ContainSingle();
        report[0].State.Should().Be(InstanceReconciliationState.Running);
        report[0].ProcessId.Should().Be(7001);

        service.RunningInstances.Should().ContainSingle()
            .Which.ProcessId.Should().Be(7001);

        _processes.StartCount.Should().Be(0, "readotar nunca pode iniciar uma segunda JVM");
        _processes.KillCount.Should().Be(0);
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeTrue();
    }

    [Fact]
    public async Task Reconcile_pid_morto_remove_lock()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");

        await WriteLockAsync(directory, 7002, DateTimeOffset.UtcNow.AddMinutes(-1));

        var report = await service.ReconcileOrphanedInstancesAsync(TestToken);

        report.Should().ContainSingle();
        report[0].State.Should().Be(InstanceReconciliationState.Removed);
        report[0].ProcessId.Should().Be(7002);
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeFalse();
        service.RunningInstances.Should().BeEmpty();
        _processes.StartCount.Should().Be(0);
    }

    [Fact]
    public async Task Reconcile_lock_corrompido_remove_e_loga()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        var lockPath = InstanceLayout.GetLockPath(directory);
        await File.WriteAllTextAsync(lockPath, "{ isto nao e um lock", TestToken);

        var report = await service.ReconcileOrphanedInstancesAsync(TestToken);

        report.Should().ContainSingle();
        report[0].State.Should().Be(InstanceReconciliationState.Corrupt);
        File.Exists(lockPath).Should().BeFalse();
        service.RunningInstances.Should().BeEmpty();
        _processes.StartCount.Should().Be(0);
        _log.Warnings.Should().Contain(
            warning => warning.Contains("instance.lock ilegivel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_pid_reciclado_remove_lock_sem_readotar()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");

        // O lock e antigo, mas o PID agora pertence a um processo que acabou de nascer.
        var lockStartedAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        _processes.AddAlive(7003, "java", DateTimeOffset.UtcNow);
        await WriteLockAsync(directory, 7003, lockStartedAt);

        var report = await service.ReconcileOrphanedInstancesAsync(TestToken);

        report.Should().ContainSingle();
        report[0].State.Should().Be(InstanceReconciliationState.Recycled);
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeFalse();
        service.RunningInstances.Should().BeEmpty();
        _processes.StartCount.Should().Be(0);
    }

    [Fact]
    public async Task Reconcile_sem_suporte_a_attach_preserva_lock_e_reporta_unknown()
    {
        using var service = CreateService(new StartOnlyProcessManager());
        var directory = CreateInstance("alpha");

        await WriteLockAsync(directory, 7006, DateTimeOffset.UtcNow.AddMinutes(-1));

        var report = await service.ReconcileOrphanedInstancesAsync(TestToken);

        report.Should().ContainSingle();
        report[0].State.Should().Be(InstanceReconciliationState.Unknown);
        File.Exists(InstanceLayout.GetLockPath(directory))
            .Should().BeTrue("sem inspecao do PID nao se pode provar que ele morreu");
        service.RunningInstances.Should().BeEmpty();
    }

    [Fact]
    public async Task Launch_com_lock_vivo_readota_e_nao_inicia_outra_jvm()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-2);

        _processes.AddAlive(7004, "java", startedAt);
        await WriteLockAsync(directory, 7004, startedAt);

        var result = await service.LaunchAsync(Context("alpha"), TestToken);

        result.Success.Should().BeTrue();
        result.ProcessId.Should().Be(7004);
        _processes.StartCount.Should().Be(0, "a instancia ja estava rodando");
        service.RunningInstances.Should().ContainSingle()
            .Which.ProcessId.Should().Be(7004);
    }

    [Fact]
    public async Task Launch_concorrente_na_mesma_instancia_inicia_um_unico_processo()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        _processes.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = service.LaunchAsync(Context("alpha"), TestToken);
        await _processes.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestToken);

        InstanceLaunchResult secondResult;
        try
        {
            secondResult = await service.LaunchAsync(Context("alpha"), TestToken)
                .WaitAsync(TimeSpan.FromSeconds(5), TestToken);
        }
        finally
        {
            _processes.StartGate.SetResult();
        }

        secondResult.Success.Should().BeFalse("a reserva pertence ao lancamento em andamento");
        _processes.StartCount.Should().Be(1, "o segundo lancamento nao pode iniciar outra JVM");

        var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(5), TestToken);
        firstResult.Success.Should().BeTrue();
        _processes.StartCount.Should().Be(1);
        File.Exists(InstanceLockFile.GetLaunchReservationPath(directory)).Should().BeFalse();
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeTrue();
    }

    [Fact]
    public async Task Launch_com_falha_no_start_libera_a_reserva()
    {
        using var service = CreateService(new StartOnlyProcessManager());
        var directory = CreateInstance("alpha");

        var result = await service.LaunchAsync(Context("alpha"), TestToken);

        result.Success.Should().BeFalse();
        File.Exists(InstanceLockFile.GetLaunchReservationPath(directory))
            .Should().BeFalse("falha no Process.Start nao pode deixar a instancia travada");
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeFalse();
    }

    [Fact]
    public async Task Launch_com_reserva_viva_de_outro_launcher_nao_inicia_processo()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        var reservationPath = InstanceLockFile.GetLaunchReservationPath(directory);
        await File.WriteAllTextAsync(reservationPath, "reserva de outro launcher", TestToken);

        var result = await service.LaunchAsync(Context("alpha"), TestToken);

        result.Success.Should().BeFalse();
        _processes.StartCount.Should().Be(0);
        File.Exists(reservationPath).Should().BeTrue("reserva viva nao pertence a este lancamento");
    }

    [Fact]
    public async Task Launch_descarta_reserva_expirada_e_inicia()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        var reservationPath = InstanceLockFile.GetLaunchReservationPath(directory);
        await File.WriteAllTextAsync(reservationPath, "reserva de um launcher que caiu", TestToken);
        File.SetLastWriteTimeUtc(
            reservationPath,
            DateTime.UtcNow - InstanceLockFile.LaunchReservationLifetime - TimeSpan.FromMinutes(1));

        var result = await service.LaunchAsync(Context("alpha"), TestToken);

        result.Success.Should().BeTrue("reserva expirada e descartada, nao bloqueia para sempre");
        _processes.StartCount.Should().Be(1);
        File.Exists(reservationPath).Should().BeFalse();
    }

    [Fact]
    public async Task Reconcile_pid_vivo_com_nome_divergente_nao_adota_e_Stop_nao_mata()
    {
        using var service = CreateService();
        var directory = CreateInstance("alpha");
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-2);

        _processes.AddAlive(7100, "outro-processo", startedAt);
        await WriteLockAsync(directory, 7100, startedAt);

        var report = await service.ReconcileOrphanedInstancesAsync(TestToken);

        report.Should().ContainSingle();
        report[0].State.Should().Be(InstanceReconciliationState.Recycled);
        report[0].ProcessId.Should().Be(7100);
        service.RunningInstances.Should().BeEmpty("PID de outro processo nao e a JVM da instancia");
        File.Exists(InstanceLayout.GetLockPath(directory)).Should().BeFalse();

        (await service.StopAsync("alpha", TestToken)).Should().BeFalse();
        _processes.KillCount.Should().Be(0, "Stop nunca pode matar um processo alheio");
        _processes.HasAlive(7100).Should().BeTrue();
    }

    [Fact]
    public async Task Dispose_do_servico_nao_mata_o_processo_readotado()
    {
        var service = CreateService();
        var directory = CreateInstance("alpha");
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-1);

        _processes.AddAlive(7005, "java", startedAt);
        await WriteLockAsync(directory, 7005, startedAt);
        await service.ReconcileOrphanedInstancesAsync(TestToken);

        service.Dispose();

        _processes.KillCount.Should().Be(0, "shutdown do launcher nao e shutdown do jogo");
        _processes.HasAlive(7005).Should().BeTrue();
        service.RunningInstances.Should().BeEmpty();
    }

    private LaunchService CreateService(IProcessManager? processManager = null) =>
        new(
            _workspace.Paths,
            _workspace.FileSystem,
            new JavaRuntimeSelector(new StubJavaManager(JavaPath)),
            processManager ?? _processes,
            _log);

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

    private sealed class StartOnlyProcessManager : IProcessManager
    {
        public Task<IProcessHandle> StartAsync(ProcessStartRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException("O teste nao inicia processos por este adapter.");
    }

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
