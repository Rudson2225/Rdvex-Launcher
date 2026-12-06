using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Desktop.Cli;

namespace Rdvex.UnitTests.Cli;

public sealed class CliRunnerTests
{
    private static readonly string ValidSha256 = new('a', 64);

    [Fact]
    public async Task ListInstances_emite_array_json_com_os_campos_do_contrato()
    {
        var commands = new FakeCommands();
        commands.Instances.Add(Manifest("um", "Um"));
        commands.Instances.Add(Manifest("dois", "Dois"));
        commands.Statuses.Add(new InstanceRuntimeStatus { InstanceId = "um", IsRunning = true, ProcessId = 4321 });
        commands.Statuses.Add(new InstanceRuntimeStatus { InstanceId = "dois", IsRunning = false });

        var (runner, stdout, stderr, http) = CreateRunner(commands);
        using (http)
        {
            var exit = await runner.RunAsync(
                new CliCommand { Kind = CliCommandKind.ListInstances },
                TestContext.Current.CancellationToken);

            exit.Should().Be(0);
            stderr.ToString().Should().BeEmpty();
        }

        using var json = JsonDocument.Parse(stdout.ToString());
        json.RootElement.GetArrayLength().Should().Be(2);

        var first = json.RootElement[0];
        first.GetProperty("id").GetString().Should().Be("um");
        first.GetProperty("name").GetString().Should().Be("Um");
        first.GetProperty("minecraftVersion").GetString().Should().Be("1.21.1");
        first.GetProperty("loader").GetString().Should().Be("fabric");
        first.GetProperty("running").GetBoolean().Should().BeTrue();
        first.GetProperty("processId").GetInt32().Should().Be(4321);

        var second = json.RootElement[1];
        second.GetProperty("running").GetBoolean().Should().BeFalse();
        second.TryGetProperty("processId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ListInstances_sem_instancias_emite_array_vazio()
    {
        var (runner, stdout, _, http) = CreateRunner(new FakeCommands());
        using (http)
        {
            var exit = await runner.RunAsync(
                new CliCommand { Kind = CliCommandKind.ListInstances },
                TestContext.Current.CancellationToken);

            exit.Should().Be(0);
        }

        stdout.ToString().Trim().Should().Be("[]");
    }

    [Fact]
    public async Task CheckJava_sem_java_sai_com_1()
    {
        var (runner, stdout, stderr, http) = CreateRunner(new FakeCommands());
        using (http)
        {
            var exit = await runner.RunAsync(
                new CliCommand { Kind = CliCommandKind.CheckJava },
                TestContext.Current.CancellationToken);

            exit.Should().Be(1);
        }

        stdout.ToString().Should().BeEmpty();
        stderr.ToString().Should().Contain("Nenhum Java");
    }

    [Fact]
    public async Task CheckJava_com_java_imprime_major_vendor_e_path()
    {
        var commands = new FakeCommands();
        commands.JavaRuntimes.Add(new JavaRuntime
        {
            Id = "temurin-21",
            ExecutablePath = "/opt/jdk-21/bin/java",
            VersionString = "openjdk version \"21.0.1\"",
            MajorVersion = 21,
            Vendor = "Eclipse Adoptium",
        });

        var (runner, stdout, stderr, http) = CreateRunner(commands);
        using (http)
        {
            var exit = await runner.RunAsync(
                new CliCommand { Kind = CliCommandKind.CheckJava },
                TestContext.Current.CancellationToken);

            exit.Should().Be(0);
        }

        stdout.ToString().Should().Contain("21").And.Contain("Eclipse Adoptium").And.Contain("/opt/jdk-21/bin/java");
        stderr.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task Install_de_arquivo_json_instala_e_imprime_o_instance_id()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rdvex-cli-{Guid.NewGuid():N}.json");
        var json = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["instanceId"] = "teste-cli",
            ["instanceName"] = "Teste CLI",
            ["minecraftVersion"] = "1.21.1",
            ["loader"] = "vanilla",
            ["files"] = new JsonArray
            {
                new JsonObject
                {
                    ["path"] = "mods/a.jar",
                    ["url"] = "https://exemplo.invalid/a.jar",
                    ["size"] = 10,
                    ["sha256"] = ValidSha256,
                },
            },
        }.ToJsonString();

        await File.WriteAllTextAsync(path, json, TestContext.Current.CancellationToken);

        try
        {
            var commands = new FakeCommands();
            var (runner, stdout, stderr, http) = CreateRunner(commands);
            using (http)
            {
                var exit = await runner.RunAsync(
                    new CliCommand { Kind = CliCommandKind.Install, Argument = path },
                    TestContext.Current.CancellationToken);

                exit.Should().Be(0);
                commands.InstallCalls.Should().ContainSingle();
                commands.InstallCalls[0].Manifest.InstanceId.Should().Be("teste-cli");
            }

            stdout.ToString().Trim().Should().Be("teste-cli");
            stderr.ToString().Should().Contain("Downloading");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Launch_instancia_inexistente_sai_com_1_sem_chamar_launch()
    {
        var commands = new FakeCommands();
        var (runner, _, stderr, http) = CreateRunner(commands);
        using (http)
        {
            var exit = await runner.RunAsync(
                new CliCommand { Kind = CliCommandKind.Launch, Argument = "fantasma" },
                TestContext.Current.CancellationToken);

            exit.Should().Be(1);
        }

        commands.LaunchCalls.Should().BeEmpty();
        stderr.ToString().Should().Contain("fantasma");
    }

    [Fact]
    public async Task Launch_imprime_instance_id_e_pid()
    {
        var commands = new FakeCommands
        {
            Found = Manifest("abc", "ABC"),
            LaunchResult = new InstanceLaunchResult { Success = true, ProcessId = 999 },
        };

        var (runner, stdout, stderr, http) = CreateRunner(commands);
        using (http)
        {
            var exit = await runner.RunAsync(
                new CliCommand { Kind = CliCommandKind.Launch, Argument = "abc" },
                TestContext.Current.CancellationToken);

            exit.Should().Be(0);
        }

        commands.LaunchCalls.Should().ContainSingle();
        commands.LaunchCalls[0].InstanceId.Should().Be("abc");
        stdout.ToString().Should().Contain("abc").And.Contain("999");
        stderr.ToString().Should().BeEmpty();
    }

    private static (CliRunner Runner, StringWriter Stdout, StringWriter Stderr, HttpClient Http) CreateRunner(
        FakeCommands commands)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var http = LauncherServicesHttp();
        return (new CliRunner(commands, http, stdout, stderr), stdout, stderr, http);
    }

    private static HttpClient LauncherServicesHttp() => new() { Timeout = Timeout.InfiniteTimeSpan };

    private static LauncherManifest Manifest(string id, string name) => new()
    {
        InstanceId = id,
        InstanceName = name,
        MinecraftVersion = "1.21.1",
        Loader = "fabric",
    };

    private sealed class FakeCommands : ILauncherCommands
    {
        public List<JavaRuntime> JavaRuntimes { get; } = [];

        public List<LauncherManifest> Instances { get; } = [];

        public List<InstanceRuntimeStatus> Statuses { get; } = [];

        public LauncherManifest? Found { get; set; }

        public InstanceLaunchResult LaunchResult { get; set; } = new() { Success = true, ProcessId = 1 };

        public List<InstallRequest> InstallCalls { get; } = [];

        public List<InstanceLaunchContext> LaunchCalls { get; } = [];

        public Task<IReadOnlyList<JavaRuntime>> ListJavaRuntimesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JavaRuntime>>(JavaRuntimes);

        public Task<IReadOnlyList<LauncherManifest>> ListInstancesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LauncherManifest>>(Instances);

        public Task<IReadOnlyList<InstanceRuntimeStatus>> GetRuntimeStatusesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstanceRuntimeStatus>>(Statuses);

        public Task<LauncherManifest?> FindInstanceAsync(string instanceId, CancellationToken cancellationToken) =>
            Task.FromResult(Found);

        public Task<LauncherManifest> InstallAsync(
            InstallRequest request,
            IProgress<InstallProgressEvent>? progress,
            CancellationToken cancellationToken)
        {
            InstallCalls.Add(request);
            progress?.Report(new InstallProgressEvent
            {
                Stage = OperationStage.Downloading,
                FilesCompleted = 1,
                FilesTotal = 2,
            });
            return Task.FromResult(request.Manifest);
        }

        public Task<InstanceLaunchResult> LaunchAsync(
            InstanceLaunchContext context,
            CancellationToken cancellationToken)
        {
            LaunchCalls.Add(context);
            return Task.FromResult(LaunchResult);
        }
    }
}
