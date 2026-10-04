using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Instances;
using RedeNerd.Application.Modpacks;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.DownloadEngine;
using RedeNerd.Infrastructure.InstanceManagerImpl;
using RedeNerd.Infrastructure.Security;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// FASE 7's gate, end to end: a loader catalogue answered from a loopback
/// origin feeds real releases into a real installer backed by the production
/// download engine — and the compatibility surface renders the §16 verdict
/// (Fabric API ≥ 0.100 required, 0.98 found → INCOMPATÍVEL) from a real
/// resolution, not a stub.
/// </summary>
public sealed class ModLoaderGateTests
{
    [Fact]
    public async Task Installer_places_verified_loader_files_and_records_the_profile()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var harness = new Harness();

        var body = Encoding.UTF8.GetBytes("fabric-loader estavel para o teste do gate");
        origin.Add("/maven/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar", body);

        var release = ReleaseFor("fabric", "1.20.1", "0.20.1", 17, body,
            "libraries/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar",
            origin.UrlFor("/maven/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar"));

        var installation = await harness.Installer.InstallAsync("gate-instance", release, harness.Destination, progress: null, ct);

        installation.InstanceId.Should().Be("gate-instance");
        installation.InstalledPaths.Should().ContainSingle()
            .Which.Should().Be("libraries/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar");
        installation.Sha512ByPath.Should().ContainKey(installation.InstalledPaths[0]);

        var landed = await File.ReadAllBytesAsync(
            Path.Combine(harness.Destination, "libraries", "net", "fabricmc", "fabric-loader", "0.20.1", "fabric-loader-0.20.1.jar"), ct);
        landed.Should().BeEquivalentTo(body);

        // The profile is what launch reads: wrong entry point there is caught
        // here, not when the player presses "jogar".
        var profilePath = Path.Combine(harness.Destination, ".minecraft", "loader.json");
        File.Exists(profilePath).Should().BeTrue("o installer deve registar o perfil do loader");
        var profile = await File.ReadAllTextAsync(profilePath, ct);
        profile.Should().Contain("net.fabricmc.devlaunchinjector.Main");
        profile.Should().Contain("0.20.1");
    }

    [Fact]
    public async Task Installer_rejects_hash_mismatch_and_places_nothing()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var harness = new Harness();

        var served = Encoding.UTF8.GetBytes("bytes que a origem serve");
        var declared = Sha512Hex(Encoding.UTF8.GetBytes("bytes que o loader afirmava ter"));
        origin.Add("/maven/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar", served);

        var release = ReleaseFor("fabric", "1.20.1", "0.20.1", 17, null,
            "libraries/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar",
            origin.UrlFor("/maven/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar"),
            declaredSha512: declared);

        var act = async () => await harness.Installer.InstallAsync("gate-instance", release, harness.Destination, progress: null, ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
        File.Exists(Path.Combine(harness.Destination, "libraries", "net", "fabricmc", "fabric-loader", "0.20.1", "fabric-loader-0.20.1.jar"))
            .Should().BeFalse("digest errado nunca chega ao destino");
    }

    [Fact]
    public async Task Installer_fails_when_the_origin_has_no_artifact()
    {
        var ct = TestContext.Current.CancellationToken;

        // A origem não serve nada: nenhum Add. O loader não existe — e a
        // instalação diz isso em vez de deixar um diretório pela metade.
        using var origin = new LocalArtifactServer();
        using var harness = new Harness();

        var release = ReleaseFor("fabric", "1.20.1", "0.0.0-inexistente", 17, null,
            "libraries/net/fabricmc/fabric-loader/0.0.0-inexistente/fabric-loader-0.0.0-inexistente.jar",
            origin.UrlFor("/maven/net/fabricmc/fabric-loader/0.0.0-inexistente/fabric-loader-0.0.0-inexistente.jar"));

        var act = async () => await harness.Installer.InstallAsync("gate-instance", release, harness.Destination, progress: null, ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Installer_refuses_a_release_with_no_files()
    {
        var ct = TestContext.Current.CancellationToken;
        using var harness = new Harness();

        var release = new ModLoaderRelease
        {
            LoaderId = "fabric",
            MinecraftVersion = "1.20.1",
            LoaderVersion = "0.20.1",
            MinimumJavaMajor = 17,
            Files = [],
            ClasspathLibraries = [],
            MainClass = "net.fabricmc.devlaunchinjector.Main",
        };

        var act = async () => await harness.Installer.InstallAsync("gate-instance", release, harness.Destination, progress: null, ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Compatibility_gate_fabric_api_0100_required_098_found_is_incompatible()
    {
        var ct = TestContext.Current.CancellationToken;

        // A mesma situação da FASE 7, agora pela superfície real:
        // DependencyResolver resolve de verdade, CompatibilityEngine avalia.
        var fabricApi = new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "fabric-api", "network"),
            ExternalVersionId = "0.98",
            Name = "fabric-api 0.98",
            MinecraftVersions = ["1.20.1"],
            Loaders = [ModpackLoader.Fabric],
            Files = [],
            Dependencies = [],
        };

        var registry = new SingleProjectRegistry([fabricApi]);
        var resolver = new DependencyResolver(registry, Options.Create(new DependencyResolverOptions()));
        var engine = new CompatibilityEngine(resolver);

        var modX = new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "mod-x", "network"),
            ExternalVersionId = "1.0.0",
            Name = "mod-x 1.0.0",
            MinecraftVersions = ["1.20.1"],
            Loaders = [ModpackLoader.Fabric],
            Files = [],
            Dependencies =
            [
                new ModpackDependency
                {
                    ProjectId = ModpackId.Create(ModpackSource.Network, "fabric-api", "network"),
                    Kind = DependencyKind.Required,
                    VersionRange = ">=0.100",
                },
            ],
        };

        var evaluation = await engine.EvaluateModpackAsync(
            modX,
            [new JavaRuntimeInfo { Id = "j17", ExecutablePath = "/usr/bin/java", MajorVersion = 17 }],
            ct);

        evaluation.Verdict.Should().Be(CompatibilityVerdict.Incompatible);
        evaluation.Checks.Should().Contain(c =>
            c.Category == "Dependencias" &&
            c.Verdict == CompatibilityVerdict.Incompatible &&
            c.Message.Contains("0.100"));
        evaluation.Summary.Should().Contain("nao e compativel");
    }

    [Fact]
    public async Task Compatibility_gate_fabric_api_0100_found_is_compatible()
    {
        var ct = TestContext.Current.CancellationToken;

        var fabricApi = new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "fabric-api", "network"),
            ExternalVersionId = "0.100",
            Name = "fabric-api 0.100",
            MinecraftVersions = ["1.20.1"],
            Loaders = [ModpackLoader.Fabric],
            Files = [],
            Dependencies = [],
        };

        var registry = new SingleProjectRegistry([fabricApi]);
        var resolver = new DependencyResolver(registry, Options.Create(new DependencyResolverOptions()));
        var engine = new CompatibilityEngine(resolver);

        var modX = new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "mod-x", "network"),
            ExternalVersionId = "1.0.0",
            Name = "mod-x 1.0.0",
            MinecraftVersions = ["1.20.1"],
            Loaders = [ModpackLoader.Fabric],
            Files = [],
            Dependencies =
            [
                new ModpackDependency
                {
                    ProjectId = ModpackId.Create(ModpackSource.Network, "fabric-api", "network"),
                    Kind = DependencyKind.Required,
                    VersionRange = ">=0.100",
                },
            ],
        };

        var evaluation = await engine.EvaluateModpackAsync(
            modX,
            [new JavaRuntimeInfo { Id = "j17", ExecutablePath = "/usr/bin/java", MajorVersion = 17 }],
            ct);

        evaluation.Verdict.Should().Be(CompatibilityVerdict.Compatible);
    }

    private static ModLoaderRelease ReleaseFor(
        string loaderId,
        string minecraftVersion,
        string loaderVersion,
        int javaMajor,
        byte[]? body,
        string manifestPath,
        string url,
        string? declaredSha512 = null)
    {
        var sha512 = declaredSha512 ?? Sha512Hex(body ?? []);
        var file = new ModpackFile
        {
            Path = manifestPath,
            DownloadUrl = url,
            Size = body?.Length ?? 0,
            Hashes = [RedeNerd.Domain.Modpacks.FileHash.Create(HashAlgorithmKind.Sha512, sha512, isAuthoritative: true)],
        };

        return new ModLoaderRelease
        {
            LoaderId = loaderId,
            MinecraftVersion = minecraftVersion,
            LoaderVersion = loaderVersion,
            MinimumJavaMajor = javaMajor,
            Files = [file],
            ClasspathLibraries = [manifestPath],
            MainClass = "net.fabricmc.devlaunchinjector.Main",
        };
    }

    private static string Sha512Hex(byte[] content) =>
        Convert.ToHexString(SHA512.HashData(content)).ToLowerInvariant();

    /// <summary>
    /// The installer under test, wired the way production wires it — real
    /// queue, real downloader, real content-addressed cache, real hashing —
    /// on a directory of its own so nothing leaks between cases.
    /// </summary>
    private sealed class Harness : IDisposable
    {
        private readonly HttpClient _httpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

        public Harness()
        {
            var root = Path.Combine(Path.GetTempPath(), "redenerd-loader-gate", Guid.NewGuid().ToString("N"));
            Destination = Path.Combine(root, "destination");
            Directory.CreateDirectory(Destination);

            var store = new InMemoryDownloadQueue(NullLogger<InMemoryDownloadQueue>.Instance);
            var cache = new FileDownloadCache(NullLogger<FileDownloadCache>.Instance, Path.Combine(root, "cache"));

            var downloader = new HttpDownloader(
                _httpClient,
                Options.Create(new DownloaderOptions
                {
                    RetryBaseDelay = TimeSpan.FromMilliseconds(40),
                    MaxAttempts = 3,
                }),
                cache,
                NullLogger<HttpDownloader>.Instance);

            var manager = new DownloadManager(
                store,
                downloader,
                Options.Create(new DownloadManagerOptions { MaxConcurrentDownloads = 2 }),
                NullLogger<DownloadManager>.Instance);

            Manager = manager;
            Installer = new ModLoaderInstaller(
                manager,
                new PhysicalFileSystem(),
                new HashingService(),
                NullLogger<ModLoaderInstaller>.Instance);

            _root = root;
        }

        private readonly string _root;

        public string Destination { get; }

        public DownloadManager Manager { get; }

        public ModLoaderInstaller Installer { get; }

        public void Dispose()
        {
            Manager.Dispose();
            _httpClient.Dispose();

            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory is the runner's problem, never the test's.
            }
        }
    }

    private sealed class SingleProjectRegistry : IModpackProviderRegistry
    {
        private readonly IReadOnlyList<ModpackVersion> _versions;

        public SingleProjectRegistry(IReadOnlyList<ModpackVersion> versions)
        {
            _versions = versions;
        }

        public IReadOnlyList<IModpackProvider> GetEnabled() =>
            [new StubProvider(_versions)];

        public IReadOnlyList<IModpackProvider> GetAll() =>
            [new StubProvider(_versions)];

        public bool TryGet(string providerId, out IModpackProvider provider)
        {
            provider = new StubProvider(_versions);
            return string.Equals(providerId, "network", StringComparison.OrdinalIgnoreCase);
        }

        public Task<IReadOnlyList<ProviderHealth>> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderHealth>>([]);

        public Task<ProviderHealth> ProbeAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderHealth { ProviderId = providerId });
    }

    private sealed class StubProvider : IModpackProvider
    {
        private readonly IReadOnlyList<ModpackVersion> _versions;

        public StubProvider(IReadOnlyList<ModpackVersion> versions)
        {
            _versions = versions;
        }

        public string Id => "network";
        public string DisplayName => "Network (gate)";
        public bool IsEnabled => true;
        public ProviderCapabilities Capabilities => ProviderCapabilities.Versions;

        public ProviderRateLimit RateLimit => new();

        public Task<ModpackSearchResult> SearchAsync(ModpackSearchRequest request, CancellationToken ct) =>
            Task.FromResult(ModpackSearchResult.Empty);

        public Task<ModpackProject?> GetProjectAsync(string projectId, CancellationToken ct) =>
            Task.FromResult<ModpackProject?>(null);

        public Task<IReadOnlyList<ModpackVersion>> GetVersionsAsync(string projectId, CancellationToken ct) =>
            Task.FromResult(_versions.Where(v => v.ProjectId.ExternalId == projectId).ToList() as IReadOnlyList<ModpackVersion>);

        public Task<ModpackVersion?> GetVersionAsync(string projectId, string versionId, CancellationToken ct) =>
            Task.FromResult(_versions.FirstOrDefault(v => v.ProjectId.ExternalId == projectId && v.ExternalVersionId == versionId));

        public Task<DependencyResolutionResult> ResolveDependenciesAsync(ModpackVersion version, CancellationToken ct) =>
            Task.FromResult(new DependencyResolutionResult { Success = true });

        public Task<DownloadPlan> CreateDownloadPlanAsync(ModpackVersion version, CancellationToken ct) =>
            Task.FromResult(DownloadPlan.Empty(version.ProjectId, version.ExternalVersionId));
    }
}
