using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Application.Java;
using Rdvex.Launcher.Core.Domain.Errors;

namespace Rdvex.Launcher.Core.Tests.Java;

public sealed class JavaRuntimeSelectorTests : IDisposable
{
    private readonly List<string> _tempRoots = [];

    public void Dispose()
    {
        foreach (var root in _tempRoots)
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        GC.SuppressFinalize(this);
    }
    [Theory]
    [InlineData(17, 17, true)]
    [InlineData(16, 17, false)]
    [InlineData(25, 17, false)]
    public void Compatibilidade_respeita_piso_e_teto(int major, int requiredMajor, bool expected)
    {
        var runtime = Runtime("java-17", major);
        var requirement = new JavaRequirement { MinimumMajor = requiredMajor, MaximumMajor = requiredMajor + 4 };

        JavaRuntimeSelector.IsCompatible(runtime, requirement).Should().Be(expected);
    }

    [Fact]
    public void Arquitetura_diferente_nao_atende_mas_desconhecida_passa()
    {
        var arm = Runtime("java-arm", 17, ArchitectureKind.Arm64);
        var unknown = Runtime("java-unknown", 17, ArchitectureKind.Unknown);
        var requirement = new JavaRequirement { MinimumMajor = 17, Architecture = ArchitectureKind.X64 };

        JavaRuntimeSelector.IsCompatible(arm, requirement).Should().BeFalse();
        JavaRuntimeSelector.IsCompatible(unknown, requirement).Should().BeTrue();
    }

    [Fact]
    public async Task Selecao_prefere_o_mais_proximo_do_piso_que_o_publicador_pediu()
    {
        var manager = new FakeJavaManager(
            Runtime("java-25", 25),
            Runtime("java-21", 21),
            Runtime("java-17", 17),
            Runtime("java-8", 8));
        var selector = new JavaRuntimeSelector(manager);

        var selected = await selector.SelectAsync(
            new JavaRequirement { MinimumMajor = 17 },
            TestContext.Current.CancellationToken);

        selected.Should().NotBeNull();
        selected!.Id.Should().Be("java-17");
    }

    [Fact]
    public async Task Executavel_preferido_do_publicador_vence_a_ordem()
    {
        var preferred = "/opt/java-21/bin/java";
        var manager = new FakeJavaManager(
            Runtime("java-17", 17),
            Runtime("java-21", 21, executablePath: preferred));
        var selector = new JavaRuntimeSelector(manager);

        var selected = await selector.SelectAsync(
            new JavaRequirement { MinimumMajor = 17, PreferredExecutablePath = preferred },
            TestContext.Current.CancellationToken);

        selected!.Id.Should().Be("java-21");
    }

    [Fact]
    public async Task Sem_nenhum_java_o_erro_e_JavaNotFound()
    {
        var selector = new JavaRuntimeSelector(new FakeJavaManager());

        var act = () => selector.SelectRequiredAsync(
            new JavaRequirement { MinimumMajor = 17 },
            TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.JavaNotFound);
    }

    [Fact]
    public async Task Com_java_incompativel_o_erro_e_JavaIncompatible_com_o_que_foi_detectado()
    {
        var selector = new JavaRuntimeSelector(new FakeJavaManager(Runtime("java-8", 8)));

        var act = () => selector.SelectRequiredAsync(
            new JavaRequirement { MinimumMajor = 17 },
            TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception =>
                exception.Code == LauncherErrorCode.JavaIncompatible &&
                exception.Context["detected"].Contains('8'));
    }

    [Fact]
    public async Task Override_manual_fora_dos_caminhos_detectados_e_retornado()
    {
        var executable = CreateJavaExecutable();
        var selector = new JavaRuntimeSelector(new FakeJavaManager(Runtime("java-17", 17)));

        var selected = await selector.SelectAsync(
            new JavaRequirement { MinimumMajor = 17, PreferredExecutablePath = executable },
            TestContext.Current.CancellationToken);

        selected.Should().NotBeNull();
        selected!.ExecutablePath.Should().Be(executable);
    }

    [Fact]
    public async Task Override_manual_inexistente_cai_no_fallback_detectado()
    {
        var selector = new JavaRuntimeSelector(new FakeJavaManager(Runtime("java-17", 17)));

        var selected = await selector.SelectRequiredAsync(
            new JavaRequirement
            {
                MinimumMajor = 17,
                PreferredExecutablePath = Path.Combine(Path.GetTempPath(), "rdvex-nao-existe", "java"),
            },
            TestContext.Current.CancellationToken);

        selected.Id.Should().Be("java-17");
    }

    [Fact]
    public async Task Override_manual_sozinho_dispensa_a_deteccao()
    {
        var executable = CreateJavaExecutable();
        var selector = new JavaRuntimeSelector(new FakeJavaManager());

        var selected = await selector.SelectRequiredAsync(
            new JavaRequirement { MinimumMajor = 17, PreferredExecutablePath = executable },
            TestContext.Current.CancellationToken);

        selected.ExecutablePath.Should().Be(executable);
    }

    private string CreateJavaExecutable()
    {
        var root = Directory.CreateTempSubdirectory("rdvex-java-").FullName;
        _tempRoots.Add(root);

        var executable = Path.Combine(root, "fora-da-deteccao", "bin", "java");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, string.Empty);
        return executable;
    }

    private static JavaRuntime Runtime(
        string id,
        int major,
        ArchitectureKind architecture = ArchitectureKind.X64,
        string? executablePath = null) =>
        new()
        {
            Id = id,
            ExecutablePath = executablePath ?? $"/opt/{id}/bin/java",
            VersionString = $"openjdk {major}.0.0",
            MajorVersion = major,
            Architecture = architecture,
        };

    private sealed class FakeJavaManager(params JavaRuntime[] runtimes) : IJavaManager
    {
        public Task<IReadOnlyList<JavaRuntime>> DetectRuntimesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JavaRuntime>>(runtimes);

        public async Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken) =>
            await new JavaRuntimeSelector(this).SelectAsync(requirement, cancellationToken);
    }
}
