using System.Diagnostics;
using System.Globalization;
using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;
using Rdvex.Launcher.Desktop.Platform.Linux;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// Integracao Linux real do PID lock: inicia um <c>sleep 30</c> pelo caminho
/// normal do <see cref="LauncherCore"/>, derruba o launcher (Dispose) sem matar
/// o filho, e um segundo launcher readota o mesmo PID sem reiniciar o processo.
/// </summary>
public sealed class InstanceLockLinuxIntegrationTests
{
    [Fact]
    public async Task Filho_sobrevive_ao_launcher_e_reconcile_readota_o_mesmo_pid()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var sleepPath = File.Exists("/usr/bin/sleep")
            ? "/usr/bin/sleep"
            : File.Exists("/bin/sleep") ? "/bin/sleep" : null;

        if (sleepPath is null)
        {
            return;
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rdvex-orphan-{Guid.NewGuid():N}");
        var paths = new TestPathProvider(root);
        var fileSystem = new SystemFileSystem();
        const string instanceId = "orphan-demo";
        var instanceDirectory = paths.GetInstanceDirectory(instanceId);
        var scriptPath = Path.Combine(root, "java");

        LauncherCore? firstLauncher = null;
        LauncherCore? secondLauncher = null;
        var processId = 0;

        try
        {
            Directory.CreateDirectory(instanceDirectory);

            // O manager exige um executavel terminado em "java"; o script atende ao
            // contrato e o exec vira o sleep pedido, no mesmo PID.
            await File.WriteAllTextAsync(scriptPath, $"#!/bin/sh\nexec {sleepPath} 30\n", cancellationToken);
            File.SetUnixFileMode(
                scriptPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var javaManager = new FakeJavaManager(scriptPath);
            firstLauncher = CreateLauncherCore(paths, javaManager);

            var result = await firstLauncher.LaunchAsync(
                new InstanceLaunchContext
                {
                    InstanceId = instanceId,
                    InstanceName = "Instancia orfa",
                    Manifest = new LauncherManifest
                    {
                        InstanceId = instanceId,
                        InstanceName = "Instancia orfa",
                        MinecraftVersion = "1.20.1",
                    },
                    JavaPath = scriptPath,
                },
                cancellationToken);

            result.Success.Should().BeTrue(result.ErrorMessage);
            processId = checked((int)result.ProcessId!.Value);
            processId.Should().BePositive();

            var snapshot = await InstanceLockFile.ReadAsync(fileSystem, instanceDirectory, cancellationToken);
            snapshot.Should().NotBeNull();
            snapshot!.Pid.Should().Be(processId);
            snapshot.InstanceId.Should().Be(instanceId);
            snapshot.ExecutablePath.Should().Be(scriptPath);
            IsAlive(processId).Should().BeTrue("o sleep precisa ter comecado de verdade");

            AssertOwnSession(processId);

            // "Matar" o launcher: Dispose solta o handle, nao encerra o filho.
            firstLauncher.Dispose();
            firstLauncher = null;

            await Task.Delay(200, cancellationToken);
            IsAlive(processId).Should().BeTrue("o filho nao pode morrer junto com o launcher");

            // O script de teste executa "sleep": o nome real do processo diverge do
            // wrapper gravado no lock. O segundo launcher recusa readotar (nao mata
            // processo alheio) e remove o lock.
            secondLauncher = CreateLauncherCore(paths, javaManager);
            var wrapperReport = await secondLauncher.ReconcileOrphanedInstancesAsync(cancellationToken);

            wrapperReport.Should().ContainSingle();
            wrapperReport[0].InstanceId.Should().Be(instanceId);
            wrapperReport[0].State.Should().Be(InstanceReconciliationState.Recycled);
            wrapperReport[0].ProcessId.Should().Be(processId);
            IsAlive(processId).Should().BeTrue("recusar a readocao nao pode matar o filho");

            // Lock de uma JVM cujo executavel tem o nome real do processo: readota
            // o mesmo PID sem reiniciar nada.
            await InstanceLockFile.WriteAsync(
                fileSystem,
                instanceDirectory,
                snapshot! with { ExecutablePath = sleepPath },
                cancellationToken);

            var report = await secondLauncher.ReconcileOrphanedInstancesAsync(cancellationToken);

            report.Should().ContainSingle();
            report[0].InstanceId.Should().Be(instanceId);
            report[0].State.Should().Be(InstanceReconciliationState.Running);
            report[0].ProcessId.Should().Be(processId);
            IsAlive(processId).Should().BeTrue("readotar nao pode reiniciar a JVM");
        }
        finally
        {
            secondLauncher?.Dispose();
            firstLauncher?.Dispose();
            await KillQuietlyAsync(processId);
            TryDeleteDirectory(root);
        }
    }

    private static LauncherCore CreateLauncherCore(IPathProvider paths, IJavaManager javaManager) =>
        new(
            new LauncherCoreOptions
            {
                PathProvider = paths,
                FileSystem = new SystemFileSystem(),
                JavaManager = javaManager,
                ProcessManager = new LinuxProcessManager(),
                Log = Rdvex.Launcher.Core.Abstractions.NullLauncherLog.Instance,
            });

    /// <summary>Confirma que o setsid deu ao filho uma sessao diferente da do teste.</summary>
    private static void AssertOwnSession(int processId)
    {
        if (!File.Exists("/usr/bin/setsid") && !File.Exists("/bin/setsid"))
        {
            return;
        }

        var childSession = ReadSessionId(processId);
        var testSession = ReadSessionId(Environment.ProcessId);

        childSession.Should().NotBeNull();
        testSession.Should().NotBeNull();
        childSession.Should().NotBe(
            testSession,
            "o filho deve rodar em sessao propria (setsid) para nao receber SIGINT/SIGHUP do terminal");
    }

    private static int? ReadSessionId(int processId)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{processId}/stat");
            var closingParenthesis = stat.LastIndexOf(')');
            if (closingParenthesis < 0)
            {
                return null;
            }

            // Depois de "pid (comm)": state ppid pgrp session ... — session e o 4o campo.
            var fields = stat[(closingParenthesis + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 3 &&
                   int.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var session)
                ? session
                : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool IsAlive(int processId)
    {
        if (processId <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task KillQuietlyAsync(int processId)
    {
        if (processId <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(timeout.Token);
            }
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class TestPathProvider(string root) : IPathProvider
    {
        public string RootDirectory { get; } = root;

        public string InstancesDirectory => Path.Combine(RootDirectory, "instances");

        public string CacheDirectory => Path.Combine(RootDirectory, "cache");

        public string BackupsDirectory => Path.Combine(RootDirectory, "backups");

        public string LogsDirectory => Path.Combine(RootDirectory, "logs");

        public string GetInstanceDirectory(string instanceId) =>
            Path.Combine(InstancesDirectory, instanceId);

        public string GetStagingDirectory(string instanceId) =>
            Path.Combine(InstancesDirectory, ".staging", instanceId);
    }

    private sealed class FakeJavaManager(string executablePath) : IJavaManager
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
