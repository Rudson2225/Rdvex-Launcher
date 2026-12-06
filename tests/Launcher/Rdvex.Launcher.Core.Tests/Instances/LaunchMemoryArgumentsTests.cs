using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Java;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

/// <summary>
/// Argumentos de memoria da JVM: os flags existem so quando configurados e
/// nunca duplicam um -Xms/-Xmx que o usuario ja passou. Roda contra o
/// <see cref="FakeProcessManager"/>: nenhuma JVM real sobe.
/// </summary>
public sealed class LaunchMemoryArgumentsTests : IDisposable
{
    private const string JavaPath = "/opt/rdvex/java/bin/java";

    private readonly TestWorkspace _workspace = new();
    private readonly FakeProcessManager _processes = new();
    private readonly RecordingLauncherLog _log = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Minima_e_maxima_viram_Xms_e_Xmx_antes_do_classpath()
    {
        var arguments = await LaunchArgumentsAsync(minimumMb: 1536, maximumMb: 6144);

        arguments.Should().Contain("-Xms1536M");
        arguments.Should().Contain("-Xmx6144M");
        arguments.ToList().IndexOf("-Xms1536M").Should().BeLessThan(arguments.ToList().IndexOf("-cp"));
        arguments.ToList().IndexOf("-Xmx6144M").Should().BeLessThan(arguments.ToList().IndexOf("-cp"));
    }

    [Fact]
    public async Task Sem_memoria_configurada_nao_emite_flags()
    {
        var arguments = await LaunchArgumentsAsync();

        arguments.Should().NotContain(argument => argument.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase));
        arguments.Should().NotContain(argument => argument.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MemoryMb_legado_continua_valendo_como_Xmx_e_metade_em_Xms()
    {
        var arguments = await LaunchArgumentsAsync(memoryMb: 2048);

        arguments.Should().Contain("-Xms1024M");
        arguments.Should().Contain("-Xmx2048M");
    }

    [Fact]
    public async Task Min_e_Max_tem_precedencia_sobre_MemoryMb()
    {
        var arguments = await LaunchArgumentsAsync(memoryMb: 8000, minimumMb: 1024, maximumMb: 4096);

        arguments.Should().Contain("-Xms1024M");
        arguments.Should().Contain("-Xmx4096M");
        arguments.Should().NotContain("-Xms4000M");
        arguments.Should().NotContain("-Xmx8000M");
    }

    [Fact]
    public async Task Argumentos_extras_com_o_mesmo_flag_nao_sao_duplicados()
    {
        var arguments = await LaunchArgumentsAsync(
            minimumMb: 512,
            maximumMb: 4096,
            additionalArguments: "-Xms3G -Xmx6G -Dteste=1");

        arguments.Should().Contain("-Xms3G");
        arguments.Should().Contain("-Xmx6G");
        arguments.Should().NotContain("-Xms512M");
        arguments.Should().NotContain("-Xmx4096M");
        arguments.Count(argument => argument.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        arguments.Count(argument => argument.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
    }

    [Fact]
    public async Task Flags_JVM_e_classpath_vem_antes_da_main_class_e_argumentos_do_jogo_depois()
    {
        var arguments = await LaunchArgumentsAsync(
            minimumMb: 1024,
            maximumMb: 4096,
            additionalArguments: "-Xss2M -Dteste=1 --width 1280");

        var mainClass = arguments.ToList().IndexOf("net.minecraft.client.main.MainClass");
        mainClass.Should().BeGreaterThan(-1);

        foreach (var jvmArgument in new[] { "-Xms1024M", "-Xmx4096M", "-Xss2M", "-Dteste=1", "-cp" })
        {
            arguments.ToList().IndexOf(jvmArgument).Should().BeLessThan(mainClass, jvmArgument);
        }

        arguments.ToList().IndexOf("--width").Should().BeGreaterThan(mainClass);
        arguments.ToList().IndexOf("1280").Should().BeGreaterThan(mainClass);
    }

    private async Task<IReadOnlyList<string>> LaunchArgumentsAsync(
        int? memoryMb = null,
        int? minimumMb = null,
        int? maximumMb = null,
        string? additionalArguments = null)
    {
        using var service = new LaunchService(
            _workspace.Paths,
            _workspace.FileSystem,
            new JavaRuntimeSelector(new StubJavaManager(JavaPath)),
            _processes,
            _log);

        var directory = _workspace.Paths.GetInstanceDirectory("alpha");
        _workspace.FileSystem.CreateDirectory(directory);

        var manifest = TestData.Manifest("alpha");
        var result = await service.LaunchAsync(
            new InstanceLaunchContext
            {
                InstanceId = manifest.InstanceId,
                InstanceName = manifest.InstanceName,
                Manifest = manifest,
                MemoryMb = memoryMb,
                MinimumMemoryMb = minimumMb,
                MaximumMemoryMb = maximumMb,
                AdditionalArguments = additionalArguments,
            },
            TestToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        return _processes.Requests.Should().ContainSingle().Subject.Arguments;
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
