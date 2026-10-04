using FluentAssertions;
using NSubstitute;
using RedeNerd.Application.Instances;
using RedeNerd.Application.Modpacks;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;
using Xunit;

namespace RedeNerd.UnitTests.Providers;

/// <summary>
/// Tests for <see cref="CompatibilityEngine"/> compatibility evaluation.
/// </summary>
public sealed class CompatibilityEngineTests
{
    private readonly IDependencyResolver _dependencyResolver = Substitute.For<IDependencyResolver>();
    private readonly CompatibilityEngine _engine;

    public CompatibilityEngineTests()
    {
        _engine = new CompatibilityEngine(_dependencyResolver);
    }

    [Fact]
    public async Task EvaluateAsync_returns_compatible_when_java_requirement_met()
    {
        var instance = CreateInstance(javaMajorVersion: 17);
        var runtimes = CreateRuntimes(17, 21);

        var result = await _engine.EvaluateAsync(instance, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Compatible);
        result.Checks.Should().Contain(c => c.Category == "Java" && c.Verdict == CompatibilityVerdict.Compatible);
    }

    [Fact]
    public async Task EvaluateAsync_returns_incompatible_when_java_not_found()
    {
        var instance = CreateInstance(javaMajorVersion: 17);
        var runtimes = CreateRuntimes(8, 21);

        var result = await _engine.EvaluateAsync(instance, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Incompatible);
        result.Checks.Should().Contain(c =>
            c.Category == "Java" &&
            c.Verdict == CompatibilityVerdict.Incompatible);
    }

    [Fact]
    public async Task EvaluateAsync_returns_warning_when_java_not_specified()
    {
        var instance = CreateInstance(javaMajorVersion: null);
        var runtimes = CreateRuntimes(17);

        var result = await _engine.EvaluateAsync(instance, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Warning);
        result.Checks.Should().Contain(c =>
            c.Category == "Java" &&
            c.Verdict == CompatibilityVerdict.Warning);
    }

    [Fact]
    public async Task EvaluateAsync_includes_minecraft_version_check()
    {
        var instance = CreateInstance(javaMajorVersion: 17, mcVersion: "1.20.1");
        var runtimes = CreateRuntimes(17);

        var result = await _engine.EvaluateAsync(instance, runtimes, TestContext.Current.CancellationToken);

        result.Checks.Should().Contain(c =>
            c.Category == "Minecraft" &&
            c.Message.Contains("1.20.1"));
    }

    [Fact]
    public async Task EvaluateAsync_includes_os_check()
    {
        var instance = CreateInstance(javaMajorVersion: 17);
        var runtimes = CreateRuntimes(17);

        var result = await _engine.EvaluateAsync(instance, runtimes, TestContext.Current.CancellationToken);

        result.Checks.Should().Contain(c => c.Category == "Sistema Operacional");
    }

    [Fact]
    public async Task EvaluateAsync_includes_disk_space_check()
    {
        var instance = CreateInstance(javaMajorVersion: 17);
        var runtimes = CreateRuntimes(17);

        var result = await _engine.EvaluateAsync(instance, runtimes, TestContext.Current.CancellationToken);

        result.Checks.Should().Contain(c => c.Category == "Espaco em Disco");
    }

    [Fact]
    public async Task EvaluateModpackAsync_returns_compatible_when_java_available()
    {
        var version = CreateModpackVersion(mcVersions: ["1.20.1"]);
        var runtimes = CreateRuntimes(17);

        _dependencyResolver.ResolveAsync(Arg.Any<ModpackVersion>(), Arg.Any<CancellationToken>())
            .Returns(new DependencyResolutionResult
            {
                Success = true,
                Graph = new DependencyGraph { Nodes = [], Edges = [] },
                Diagnostics = [],
            });

        var result = await _engine.EvaluateModpackAsync(version, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Compatible);
    }

    [Fact]
    public async Task EvaluateModpackAsync_returns_incompatible_when_java_missing()
    {
        var version = CreateModpackVersion(mcVersions: ["1.20.1"]);
        var runtimes = CreateRuntimes(8);

        _dependencyResolver.ResolveAsync(Arg.Any<ModpackVersion>(), Arg.Any<CancellationToken>())
            .Returns(new DependencyResolutionResult
            {
                Success = true,
                Graph = new DependencyGraph { Nodes = [], Edges = [] },
                Diagnostics = [],
            });

        var result = await _engine.EvaluateModpackAsync(version, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Incompatible);
    }

    [Fact]
    public async Task EvaluateModpackAsync_includes_minecraft_version_info()
    {
        var version = CreateModpackVersion(mcVersions: ["1.20.1", "1.20.4"]);
        var runtimes = CreateRuntimes(17);

        _dependencyResolver.ResolveAsync(Arg.Any<ModpackVersion>(), Arg.Any<CancellationToken>())
            .Returns(new DependencyResolutionResult
            {
                Success = true,
                Graph = new DependencyGraph { Nodes = [], Edges = [] },
                Diagnostics = [],
            });

        var result = await _engine.EvaluateModpackAsync(version, runtimes, TestContext.Current.CancellationToken);

        result.Checks.Should().Contain(c =>
            c.Category == "Minecraft" &&
            c.Message.Contains("1.20.1") &&
            c.Message.Contains("1.20.4"));
    }

    [Fact]
    public async Task EvaluateModpackAsync_includes_loader_info()
    {
        var version = CreateModpackVersion(mcVersions: ["1.20.1"], loaders: [ModpackLoader.Fabric]);
        var runtimes = CreateRuntimes(17);

        _dependencyResolver.ResolveAsync(Arg.Any<ModpackVersion>(), Arg.Any<CancellationToken>())
            .Returns(new DependencyResolutionResult
            {
                Success = true,
                Graph = new DependencyGraph { Nodes = [], Edges = [] },
                Diagnostics = [],
            });

        var result = await _engine.EvaluateModpackAsync(version, runtimes, TestContext.Current.CancellationToken);

        result.Checks.Should().Contain(c =>
            c.Category == "Minecraft" &&
            c.Details!.Contains("Fabric"));
    }

    [Fact]
    public async Task EvaluateModpackAsync_section16_scenario_fabric_api_incompatible()
    {
        // FASE 7 gate, through the compatibility surface: o mod X exige
        // Fabric API >= 0.100 e só existe 0.98 → INCOMPATÍVEL.
        var version = CreateModpackVersion(mcVersions: ["1.20.1"], loaders: [ModpackLoader.Fabric]);
        var runtimes = CreateRuntimes(17);

        _dependencyResolver.ResolveAsync(Arg.Any<ModpackVersion>(), Arg.Any<CancellationToken>())
            .Returns(new DependencyResolutionResult
            {
                Success = false,
                Graph = new DependencyGraph { Nodes = [], Edges = [] },
                Diagnostics =
                [
                    new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = "O mod X exige Fabric API >= 0.100. Encontrado 0.98. INCOMPATÍVEL",
                        Subject = "mod-x",
                        Required = ">=0.100",
                        Found = "0.98",
                    }
                ],
            });

        var result = await _engine.EvaluateModpackAsync(version, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Incompatible);
        result.Checks.Should().Contain(c =>
            c.Category == "Dependencias" &&
            c.Verdict == CompatibilityVerdict.Incompatible &&
            c.Message.Contains("0.100"));
        result.Summary.Should().Contain("nao e compativel");
    }

    [Fact]
    public async Task EvaluateModpackAsync_reports_dependency_errors()
    {
        var version = CreateModpackVersion(mcVersions: ["1.20.1"]);
        var runtimes = CreateRuntimes(17);

        _dependencyResolver.ResolveAsync(Arg.Any<ModpackVersion>(), Arg.Any<CancellationToken>())
            .Returns(new DependencyResolutionResult
            {
                Success = false,
                Graph = new DependencyGraph { Nodes = [], Edges = [] },
                Diagnostics =
                [
                    new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = "Missing dependency",
                        Required = "dep >= 1.0.0",
                    }
                ],
            });

        var result = await _engine.EvaluateModpackAsync(version, runtimes, TestContext.Current.CancellationToken);

        result.Verdict.Should().Be(CompatibilityVerdict.Incompatible);
        result.Checks.Should().Contain(c =>
            c.Category == "Dependencias" &&
            c.Verdict == CompatibilityVerdict.Incompatible);
    }

    private static LauncherInstance CreateInstance(int? javaMajorVersion, string mcVersion = "1.20.1")
    {
        return new LauncherInstance
        {
            Id = "test-instance",
            Name = "Test Instance",
            MinecraftVersion = mcVersion,
            ModLoader = "Fabric",
            LoaderVersion = "0.14.0",
            JavaMajorVersion = javaMajorVersion,
            InstallPath = "/tmp/test-instance",
            SizeBytes = 1024 * 1024 * 100,
        };
    }

    private static List<JavaRuntimeInfo> CreateRuntimes(params int[] majorVersions)
    {
        return majorVersions.Select(v => new JavaRuntimeInfo
        {
            Id = $"java-{v}",
            ExecutablePath = $"/usr/lib/jvm/java-{v}/bin/java",
            MajorVersion = v,
            VersionString = $"openjdk {v}.0.0",
        }).ToList();
    }

    private static ModpackVersion CreateModpackVersion(
        string[] mcVersions,
        ModpackLoader[]? loaders = null)
    {
        return new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "test-mod", "network"),
            ExternalVersionId = "1.0.0",
            Name = "Test Mod 1.0.0",
            MinecraftVersions = mcVersions,
            Loaders = (loaders ?? [ModpackLoader.Fabric]).ToArray(),
            Files = [],
            Dependencies = [],
        };
    }
}
