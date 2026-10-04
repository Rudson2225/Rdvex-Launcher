using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using RedeNerd.Application.Modpacks;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using Xunit;

namespace RedeNerd.UnitTests.Providers;

/// <summary>
/// Tests for <see cref="DependencyResolver"/> graph resolution.
///
/// Covers required/optional/conflict edges, version constraints, cycles,
/// and the §16 scenario (X needs Fabric API ≥ 0.100, found 0.98 → INCOMPATÍVEL).
/// </summary>
public sealed class DependencyResolverTests
{
    private readonly IModpackProviderRegistry _registry = Substitute.For<IModpackProviderRegistry>();
    private readonly DependencyResolver _resolver;

    public DependencyResolverTests()
    {
        _resolver = new DependencyResolver(_registry, Options.Create(new DependencyResolverOptions()));
    }

    [Fact]
    public async Task ResolveAsync_returns_empty_graph_for_version_without_dependencies()
    {
        var version = CreateVersion("root", "1.0.0", []);

        var result = await _resolver.ResolveAsync(version, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().ContainSingle();
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_resolves_required_dependency()
    {
        var depVersion = CreateVersion("dep", "1.0.0", []);
        var provider = CreateProviderWithVersions("dep", [depVersion]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "1.0.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().HaveCount(2);
        result.Graph.Nodes.Should().Contain(n => n.ProjectId.ExternalId == "dep");
    }

    [Fact]
    public async Task ResolveAsync_fails_when_required_dependency_not_found()
    {
        _registry.GetEnabled().Returns([]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("missing", "1.0.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("missing"));
    }

    [Fact]
    public async Task ResolveAsync_reports_warning_for_missing_optional_dependency()
    {
        _registry.GetEnabled().Returns([]);

        var root = CreateVersion("root", "1.0.0", [
            CreateOptionalDep("optional-missing", "1.0.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Warning &&
            d.Message.Contains("optional-missing"));
    }

    [Fact]
    public async Task ResolveAsync_detects_cycles()
    {
        var aVersion = CreateVersion("a", "1.0.0", [
            CreateRequiredDep("b", "1.0.0")
        ]);
        var bVersion = CreateVersion("b", "1.0.0", [
            CreateRequiredDep("a", "1.0.0")
        ]);

        var providerA = CreateProviderWithVersions("a", [aVersion]);
        var providerB = CreateProviderWithVersions("b", [bVersion]);
        _registry.GetEnabled().Returns([providerA, providerB]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("a", "1.0.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("Ciclo"));
    }

    [Fact]
    public async Task ResolveAsync_enforces_version_constraints()
    {
        var depVersion = CreateVersion("dep", "0.98.0", []);
        var provider = CreateProviderWithVersions("dep", [depVersion]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", ">=0.100.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("0.100.0"));
    }

    [Fact]
    public async Task ResolveAsync_reports_incompatible_dependency_in_graph()
    {
        var depVersion = CreateVersion("dep", "1.0.0", []);
        var provider = CreateProviderWithVersions("dep", [depVersion]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "1.0.0"),
            CreateIncompatibleDep("dep", "Known conflict")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("Incompatibilidade"));
    }

    [Fact]
    public async Task ResolveAsync_respects_max_depth()
    {
        var deepResolver = new DependencyResolver(_registry, Options.Create(new DependencyResolverOptions
        {
            MaxDepth = 2
        }));

        var versions = Enumerable.Range(0, 5).Select(i =>
            CreateVersion($"level-{i}", "1.0.0", [
                CreateRequiredDep($"level-{i + 1}", "1.0.0")
            ])).ToList();

        var providers = versions.Select(v => CreateProviderWithVersions(
            v.ProjectId.ExternalId, [v])).ToList();
        _registry.GetEnabled().Returns(providers);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("level-0", "1.0.0")
        ]);

        var result = await deepResolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("Profundidade máxima"));
    }

    [Fact]
    public async Task ResolveAsync_respects_max_nodes()
    {
        var limitedResolver = new DependencyResolver(_registry, Options.Create(new DependencyResolverOptions
        {
            MaxNodes = 3
        }));

        var versions = Enumerable.Range(0, 10).Select(i =>
            CreateVersion($"mod-{i}", "1.0.0", [])).ToList();

        var providers = versions.Select(v => CreateProviderWithVersions(
            v.ProjectId.ExternalId, [v])).ToList();
        _registry.GetEnabled().Returns(providers);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("mod-0", "1.0.0"),
            CreateRequiredDep("mod-1", "1.0.0"),
            CreateRequiredDep("mod-2", "1.0.0"),
            CreateRequiredDep("mod-3", "1.0.0"),
        ]);

        var result = await limitedResolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("nós"));
    }

    [Fact]
    public async Task ResolveAsync_detects_version_conflicts()
    {
        var depVersion = CreateVersion("dep", "1.0.0", []);
        var provider = CreateProviderWithVersions("dep", [depVersion]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", ">=1.0.0"),
            CreateRequiredDep("dep", "<2.0.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("Conflito"));
    }

    [Fact]
    public async Task ResolveAsync_filters_by_minecraft_version()
    {
        var compatibleVersion = CreateVersion("dep", "1.0.0", [], mcVersions: ["1.20.1"]);
        var incompatibleVersion = CreateVersion("dep", "2.0.0", [], mcVersions: ["1.19.4"]);
        var provider = CreateProviderWithVersions("dep", [compatibleVersion, incompatibleVersion]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "1.0.0", mcVersions: ["1.20.1"])
        ], mcVersions: ["1.20.1"]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().Contain(n =>
            n.ProjectId.ExternalId == "dep" &&
            n.VersionId == "1.0.0");
    }

    [Fact]
    public async Task ResolveAsync_filters_by_loader()
    {
        var fabricVersion = CreateVersion("dep", "1.0.0", [], loaders: [ModpackLoader.Fabric]);
        var forgeVersion = CreateVersion("dep", "2.0.0", [], loaders: [ModpackLoader.Forge]);
        var provider = CreateProviderWithVersions("dep", [fabricVersion, forgeVersion]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "1.0.0", loaders: [ModpackLoader.Fabric])
        ], loaders: [ModpackLoader.Fabric]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().Contain(n =>
            n.ProjectId.ExternalId == "dep" &&
            n.VersionId == "1.0.0");
    }

    [Fact]
    public async Task ResolveAsync_tilde_range_allows_patch_updates()
    {
        var v123 = CreateVersion("dep", "1.2.3", []);
        var v124 = CreateVersion("dep", "1.2.4", []);
        var v130 = CreateVersion("dep", "1.3.0", []);
        var provider = CreateProviderWithVersions("dep", [v123, v124, v130]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "~1.2.3")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().Contain(n =>
            n.ProjectId.ExternalId == "dep" &&
            n.VersionId == "1.2.4");
    }

    [Fact]
    public async Task ResolveAsync_caret_range_allows_minor_updates()
    {
        var v123 = CreateVersion("dep", "1.2.3", []);
        var v130 = CreateVersion("dep", "1.3.0", []);
        var v200 = CreateVersion("dep", "2.0.0", []);
        var provider = CreateProviderWithVersions("dep", [v123, v130, v200]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "^1.2.3")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().Contain(n =>
            n.ProjectId.ExternalId == "dep" &&
            n.VersionId == "1.3.0");
    }

    [Fact]
    public async Task ResolveAsync_range_with_space_separates_min_and_max()
    {
        var v100 = CreateVersion("dep", "1.0.0", []);
        var v150 = CreateVersion("dep", "1.5.0", []);
        var v200 = CreateVersion("dep", "2.0.0", []);
        var provider = CreateProviderWithVersions("dep", [v100, v150, v200]);
        _registry.GetEnabled().Returns([provider]);

        var root = CreateVersion("root", "1.0.0", [
            CreateRequiredDep("dep", "1.0.0 - 1.5.0")
        ]);

        var result = await _resolver.ResolveAsync(root, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().Contain(n =>
            n.ProjectId.ExternalId == "dep" &&
            n.VersionId == "1.5.0");
    }

    [Fact]
    public async Task ResolveAsync_section16_scenario_fabric_api_incompatible()
    {
        // §16 scenario: X needs Fabric API ≥ 0.100, found 0.98 → INCOMPATÍVEL
        var fabricApiVersion = CreateVersion("fabric-api", "0.98", []);
        var provider = CreateProviderWithVersions("fabric-api", [fabricApiVersion]);
        _registry.GetEnabled().Returns([provider]);

        var modX = CreateVersion("mod-x", "1.0.0", [
            CreateRequiredDep("fabric-api", ">=0.100")
        ]);

        var result = await _resolver.ResolveAsync(modX, TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Diagnostics.Should().Contain(d =>
            d.Severity == DependencyDiagnosticSeverity.Error &&
            d.Message.Contains("0.100"));
    }

    [Fact]
    public async Task ResolveAsync_section16_scenario_fabric_api_compatible()
    {
        // §16 scenario variant: X needs Fabric API ≥ 0.100, found 0.100 → COMPATÍVEL
        var fabricApiVersion = CreateVersion("fabric-api", "0.100", []);
        var provider = CreateProviderWithVersions("fabric-api", [fabricApiVersion]);
        _registry.GetEnabled().Returns([provider]);

        var modX = CreateVersion("mod-x", "1.0.0", [
            CreateRequiredDep("fabric-api", ">=0.100")
        ]);

        var result = await _resolver.ResolveAsync(modX, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Graph.Nodes.Should().Contain(n =>
            n.ProjectId.ExternalId == "fabric-api" &&
            n.VersionId == "0.100");
    }

    private static ModpackVersion CreateVersion(
        string projectId,
        string versionId,
        List<ModpackDependency> dependencies,
        string[]? mcVersions = null,
        ModpackLoader[]? loaders = null)
    {
        return new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, projectId, "network"),
            ExternalVersionId = versionId,
            Name = $"{projectId} {versionId}",
            MinecraftVersions = mcVersions ?? ["1.20.1"],
            Loaders = (loaders ?? [ModpackLoader.Fabric]).ToArray(),
            Files = [],
            Dependencies = dependencies,
        };
    }

    private static ModpackDependency CreateRequiredDep(
        string projectId,
        string versionRange,
        string[]? mcVersions = null,
        ModpackLoader[]? loaders = null)
    {
        return new ModpackDependency
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, projectId, "network"),
            VersionRange = versionRange,
            Kind = DependencyKind.Required,
            MinecraftVersions = mcVersions ?? [],
            Loaders = loaders ?? [],
        };
    }

    private static ModpackDependency CreateOptionalDep(string projectId, string versionRange)
    {
        return new ModpackDependency
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, projectId, "network"),
            VersionRange = versionRange,
            Kind = DependencyKind.Optional,
            MinecraftVersions = [],
            Loaders = [],
        };
    }

    private static ModpackDependency CreateIncompatibleDep(string projectId, string reason)
    {
        return new ModpackDependency
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, projectId, "network"),
            VersionRange = "",
            Kind = DependencyKind.Incompatible,
            IncompatibilityReason = reason,
            MinecraftVersions = [],
            Loaders = [],
        };
    }

    private static IModpackProvider CreateProviderWithVersions(string projectId, List<ModpackVersion> versions)
    {
        var provider = Substitute.For<IModpackProvider>();
        provider.Capabilities.Returns(ProviderCapabilities.Versions);
        provider.GetVersionsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(versions);
        return provider;
    }
}
