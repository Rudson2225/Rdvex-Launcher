using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Installations;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Installations;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;
using Xunit;

namespace RedeNerd.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class InstanceManagerTests(AuthApiFixture fixture) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly string[] ExpectedRepairedPaths =
    [
        ".minecraft/mods/rn-beta-api.jar",
        ".minecraft/mods/rn-beta-core.jar",
    ];

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_failed_install_leaves_the_previous_instance_byte_for_byte_untouched()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();

        var installedJar = Encoding.UTF8.GetBytes("rede-nerd-alpha 1.0.0 — pacote verificado");
        var cataloguedJar = Encoding.UTF8.GetBytes("rede-nerd-alpha 1.0.1 — corpo publicado no catalogo");

        origin.Add("/packs/rn-alpha.jar", installedJar);
        var missingArtifactUrl = origin.UrlFor("/packs/rn-alpha-next.jar");

        var services = fixture.Factory.Services;
        var hashService = services.GetRequiredService<IHashService>();
        var instanceManager = services.GetRequiredService<IInstanceManager>();
        var verifier = services.GetRequiredService<IInstanceVerifier>();
        var planner = services.GetRequiredService<IDownloadPlanner>();
        var store = services.GetRequiredService<IDownloadItemStore>();

        var projectId = ModpackId.Create(ModpackSource.Network, "rn-alpha");
        const string instanceName = "Rede Nerd Alpha";
        var instanceId = InstanceIdFor(projectId, instanceName, hashService);
        var instancesRoot = Path.Combine(Directory.GetCurrentDirectory(), "instances");
        var instancePath = Path.Combine(instancesRoot, instanceId);

        if (Directory.Exists(instancePath))
        {
            Directory.Delete(instancePath, recursive: true);
        }

        // Manifest paths are relative to .minecraft/, so that is where the pack's files live.
        Directory.CreateDirectory(Path.Combine(instancePath, ".minecraft", "mods"));
        var savesPath = Path.Combine(instancePath, ".minecraft", "saves", "mundo-alpha");
        Directory.CreateDirectory(savesPath);

        await File.WriteAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-alpha.jar"), installedJar, ct);
        await File.WriteAllBytesAsync(Path.Combine(savesPath, "level.dat"), Encoding.UTF8.GetBytes("progresso do jogador"), ct);

        var manifest = new InstanceManifest
        {
            InstanceId = instanceId,
            InstanceName = instanceName,
            Files =
            [
                new ManifestFileEntry
                {
                    Path = "mods/rn-alpha.jar",
                    Size = installedJar.Length,
                    Sha512 = Sha512Hex(installedJar),
                    IsProviderAuthoritative = true,
                    Source = ModpackSource.Network,
                    DownloadUrl = origin.UrlFor("/packs/rn-alpha.jar"),
                    IsRequired = true,
                },
            ],
            Provenance = new ManifestProvenance
            {
                Source = ModpackSource.Network,
                ProjectId = projectId.ExternalId,
                VersionId = "1.0.0",
                ProviderName = ModpackSources.NetworkId,
                InstalledAt = DateTimeOffset.UtcNow,
                IsSigned = false,
            },
        };

        var canonical = JsonSerializer.Serialize(manifest with { ManifestSha512 = null }, ManifestJson);
        manifest = manifest with { ManifestSha512 = Sha512Hex(Encoding.UTF8.GetBytes(canonical)) };

        await File.WriteAllTextAsync(
            Path.Combine(instancePath, "instance.json"),
            JsonSerializer.Serialize(manifest, ManifestJson),
            ct);

        var before = SnapshotTree(instancePath);

        var version = new ModpackVersion
        {
            ProjectId = projectId,
            ExternalVersionId = "1.0.1",
            Name = "Rede Nerd Alpha 1.0.1",
            Files =
            [
                new ModpackFile
                {
                    Path = "mods/rn-alpha.jar",
                    DownloadUrl = missingArtifactUrl,
                    Size = cataloguedJar.Length,
                    Hashes = [FileHash.Create(HashAlgorithmKind.Sha512, Sha512Hex(cataloguedJar), isAuthoritative: true)],
                    Source = ModpackSource.Network,
                    IsRequired = true,
                },
            ],
        };

        var plan = await planner.CreatePlanAsync(version, ct);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => instanceManager.InstallAsync(plan, instanceName, ct));

        var queued = await store.GetAsync("mods/rn-alpha.jar", ct);
        Assert.NotNull(queued);
        Assert.Equal(DownloadState.Failed, queued.State);

        Assert.True(Directory.Exists(instancePath));
        Assert.False(Directory.Exists(Path.Combine(instancePath, ".staging")));
        Assert.False(Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "staging", instanceId + ".install")));

        var siblingIds = Directory.GetDirectories(instancesRoot)
            .Select(directory => Path.GetFileName(directory) ?? string.Empty)
            .ToArray();
        Assert.Equal(new[] { instanceId }, siblingIds);

        var current = await instanceManager.GetAsync(instanceId, ct);
        Assert.NotNull(current);
        Assert.Equal(manifest.InstanceName, current.InstanceName);
        Assert.Equal(manifest.ManifestSha512, current.ManifestSha512);
        Assert.Equal(manifest.Files, current.Files);
        Assert.Equal(manifest.Provenance.VersionId, current.Provenance.VersionId);

        Assert.Equal(before, SnapshotTree(instancePath));

        var report = await verifier.VerifyAsync(instanceId, ct);
        Assert.True(report.IsHealthy);

        var instances = await instanceManager.ListAsync(ct);
        var listed = Assert.Single(instances);
        Assert.Equal(instanceId, listed.InstanceId);

        Directory.Delete(instancePath, recursive: true);
    }

    [Fact]
    public async Task Repair_restores_broken_files_without_touching_saves()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();

        var coreJar = Encoding.UTF8.GetBytes("rn-beta-core 1.0.0 — conteudo integro");
        var apiJar = Encoding.UTF8.GetBytes("rn-beta-api 1.0.0 — conteudo integro");
        var levelDat = Encoding.UTF8.GetBytes("progresso do mundo beta");
        var captura = Encoding.UTF8.GetBytes("captura de tela do mundo beta");

        origin.Add("/packs/rn-beta-core.jar", coreJar);
        origin.Add("/packs/rn-beta-api.jar", apiJar);

        var services = fixture.Factory.Services;
        var instanceManager = services.GetRequiredService<IInstanceManager>();
        var verifier = services.GetRequiredService<IInstanceVerifier>();

        const string instanceId = "network-repair-beta-7c19d842";
        var instancePath = Path.Combine(Directory.GetCurrentDirectory(), "instances", instanceId);

        if (Directory.Exists(instancePath))
        {
            Directory.Delete(instancePath, recursive: true);
        }

        // Manifest paths are relative to .minecraft/, so that is where the pack's files live.
        Directory.CreateDirectory(Path.Combine(instancePath, ".minecraft", "mods"));
        var savesPath = Path.Combine(instancePath, ".minecraft", "saves", "mundo-beta");
        Directory.CreateDirectory(savesPath);

        await File.WriteAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-beta-core.jar"), coreJar, ct);
        await File.WriteAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-beta-api.jar"), apiJar, ct);
        await File.WriteAllBytesAsync(Path.Combine(savesPath, "level.dat"), levelDat, ct);
        await File.WriteAllBytesAsync(Path.Combine(savesPath, "captura.png"), captura, ct);

        var manifest = new InstanceManifest
        {
            InstanceId = instanceId,
            InstanceName = "Rede Nerd Beta",
            Files =
            [
                ManifestEntryFor("mods/rn-beta-core.jar", coreJar, origin.UrlFor("/packs/rn-beta-core.jar")),
                ManifestEntryFor("mods/rn-beta-api.jar", apiJar, origin.UrlFor("/packs/rn-beta-api.jar")),
            ],
            Provenance = new ManifestProvenance
            {
                Source = ModpackSource.Network,
                ProjectId = "rn-beta",
                VersionId = "1.0.0",
                ProviderName = ModpackSources.NetworkId,
                InstalledAt = DateTimeOffset.UtcNow,
                IsSigned = false,
            },
        };

        var canonical = JsonSerializer.Serialize(manifest with { ManifestSha512 = null }, ManifestJson);
        manifest = manifest with { ManifestSha512 = Sha512Hex(Encoding.UTF8.GetBytes(canonical)) };

        await File.WriteAllTextAsync(
            Path.Combine(instancePath, "instance.json"),
            JsonSerializer.Serialize(manifest, ManifestJson),
            ct);

        File.Delete(Path.Combine(instancePath, ".minecraft", "mods", "rn-beta-core.jar"));
        await File.WriteAllTextAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-beta-api.jar"), "truncado", ct);

        var before = SnapshotTree(instancePath);
        var beforeSaves = SnapshotTree(savesPath);

        var report = await verifier.VerifyAsync(instanceId, ct);
        Assert.False(report.IsHealthy);
        Assert.Equal("mods/rn-beta-core.jar", Assert.Single(report.Missing).Path);
        Assert.Equal("mods/rn-beta-api.jar", Assert.Single(report.Corrupt).Path);

        var repaired = await instanceManager.RepairAsync(instanceId, report, ct);

        Assert.Equal(manifest.InstanceId, repaired.InstanceId);
        Assert.Equal(manifest.Files, repaired.Files);
        Assert.False(Directory.Exists(Path.Combine(instancePath, ".staging_repair")));

        Assert.True(Directory.Exists(savesPath));
        Assert.Equal(2, beforeSaves.Count);
        Assert.Equal(beforeSaves, SnapshotTree(savesPath));
        Assert.Equal(levelDat, await File.ReadAllBytesAsync(Path.Combine(savesPath, "level.dat"), ct));
        Assert.Equal(captura, await File.ReadAllBytesAsync(Path.Combine(savesPath, "captura.png"), ct));

        var after = SnapshotTree(instancePath);
        var changed = before.Keys
            .Union(after.Keys)
            .Where(path => before.GetValueOrDefault(path) != after.GetValueOrDefault(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(ExpectedRepairedPaths, changed);

        var healthy = await verifier.VerifyAsync(instanceId, ct);
        Assert.True(healthy.IsHealthy);

        Directory.Delete(instancePath, recursive: true);
    }

    [Fact]
    public async Task Install_stages_verifies_and_commits_under_the_game_directory()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();

        var coreJar = Encoding.UTF8.GetBytes("rn-gamma-core 2.0.0 — conteudo integro");
        var apiJar = Encoding.UTF8.GetBytes("rn-gamma-api 2.0.0 — conteudo integro");

        origin.Add("/packs/rn-gamma-core.jar", coreJar);
        origin.Add("/packs/rn-gamma-api.jar", apiJar);

        var services = fixture.Factory.Services;
        var hashService = services.GetRequiredService<IHashService>();
        var instanceManager = services.GetRequiredService<IInstanceManager>();
        var verifier = services.GetRequiredService<IInstanceVerifier>();
        var planner = services.GetRequiredService<IDownloadPlanner>();

        var projectId = ModpackId.Create(ModpackSource.Network, "rn-gamma");
        const string instanceName = "Rede Nerd Gamma";
        var instanceId = InstanceIdFor(projectId, instanceName, hashService);
        var instancePath = Path.Combine(Directory.GetCurrentDirectory(), "instances", instanceId);
        var stagingRoot = Path.Combine(Directory.GetCurrentDirectory(), "staging");

        DeleteIfExists(instancePath);
        DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".install"));

        try
        {
            var version = new ModpackVersion
            {
                ProjectId = projectId,
                ExternalVersionId = "2.0.0",
                Name = "Rede Nerd Gamma 2.0.0",
                Files =
                [
                    ModpackFileFor("mods/rn-gamma-core.jar", coreJar, origin.UrlFor("/packs/rn-gamma-core.jar")),
                    ModpackFileFor("mods/rn-gamma-api.jar", apiJar, origin.UrlFor("/packs/rn-gamma-api.jar")),
                ],
            };

            var plan = await planner.CreatePlanAsync(version, ct);
            var manifest = await instanceManager.InstallAsync(plan, instanceName, ct);

            Assert.Equal(instanceId, manifest.InstanceId);
            Assert.False(string.IsNullOrWhiteSpace(manifest.ManifestSha512));
            Assert.Equal(2, manifest.Files.Count);
            Assert.True(File.Exists(Path.Combine(instancePath, "instance.json")));

            // Manifest paths are relative to the game directory, so that is where the bytes are.
            Assert.Equal(coreJar, await File.ReadAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-gamma-core.jar"), ct));
            Assert.Equal(apiJar, await File.ReadAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-gamma-api.jar"), ct));

            // The swap is the whole operation: no half-built tree is left anywhere.
            Assert.False(Directory.Exists(Path.Combine(stagingRoot, instanceId + ".install")));
            Assert.False(Directory.Exists(Path.Combine(stagingRoot, instanceId + ".previous")));
            Assert.False(Directory.Exists(Path.Combine(instancePath, ".staging")));

            var report = await verifier.VerifyAsync(instanceId, ct);
            Assert.True(
                report.IsHealthy,
                string.Join("; ", report.Problems.Concat(report.Missing.Concat(report.Corrupt).Select(f => $"{f.Path}: {f.Verdict}"))));
            Assert.Empty(report.UnexpectedFiles);

            var listed = await instanceManager.ListAsync(ct);
            Assert.Contains(listed, m => m.InstanceId == instanceId);
        }
        finally
        {
            DeleteIfExists(instancePath);
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".install"));
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".previous"));
        }
    }

    [Fact]
    public async Task Update_replaces_pack_files_and_keeps_worlds_screenshots_and_config()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();

        var v1Jar = Encoding.UTF8.GetBytes("rn-delta 1.0.0 — versao instalada");
        var v2Jar = Encoding.UTF8.GetBytes("rn-delta 2.0.0 — versao nova");
        var configV1 = Encoding.UTF8.GetBytes("configuracao do pacote na 1.0.0");
        var configV2 = Encoding.UTF8.GetBytes("configuracao do pacote na 2.0.0");
        var onlyOld = Encoding.UTF8.GetBytes("arquivo de config so existe na 1.0.0");

        origin.Add("/packs/rn-delta-v1.jar", v1Jar);
        origin.Add("/packs/rn-delta-v2.jar", v2Jar);
        origin.Add("/packs/rn-delta-config-v1.toml", configV1);
        origin.Add("/packs/rn-delta-config-v2.toml", configV2);
        origin.Add("/packs/rn-delta-only-old.toml", onlyOld);

        var services = fixture.Factory.Services;
        var hashService = services.GetRequiredService<IHashService>();
        var instanceManager = services.GetRequiredService<IInstanceManager>();
        var verifier = services.GetRequiredService<IInstanceVerifier>();
        var planner = services.GetRequiredService<IDownloadPlanner>();

        var projectId = ModpackId.Create(ModpackSource.Network, "rn-delta");
        const string instanceName = "Rede Nerd Delta";
        var instanceId = InstanceIdFor(projectId, instanceName, hashService);
        var instancePath = Path.Combine(Directory.GetCurrentDirectory(), "instances", instanceId);
        var stagingRoot = Path.Combine(Directory.GetCurrentDirectory(), "staging");

        DeleteIfExists(instancePath);
        DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".install"));
        DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".update"));
        DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".previous"));

        try
        {
            var v1 = new ModpackVersion
            {
                ProjectId = projectId,
                ExternalVersionId = "1.0.0",
                Name = "Rede Nerd Delta 1.0.0",
                Files =
                [
                    ModpackFileFor("mods/rn-delta.jar", v1Jar, origin.UrlFor("/packs/rn-delta-v1.jar")),
                    ModpackFileFor("config/mod-delta.toml", configV1, origin.UrlFor("/packs/rn-delta-config-v1.toml")),
                    ModpackFileFor("config/somente-antigo.toml", onlyOld, origin.UrlFor("/packs/rn-delta-only-old.toml")),
                ],
            };

            await instanceManager.InstallAsync(await planner.CreatePlanAsync(v1, ct), instanceName, ct);

            // The player's own material, accumulated between versions.
            var worldPath = Path.Combine(instancePath, ".minecraft", "saves", "mundo-delta");
            var screenshotsPath = Path.Combine(instancePath, ".minecraft", "screenshots");
            var configPath = Path.Combine(instancePath, ".minecraft", "config");
            Directory.CreateDirectory(worldPath);
            Directory.CreateDirectory(screenshotsPath);
            Directory.CreateDirectory(configPath);

            var levelDat = Encoding.UTF8.GetBytes("progresso do mundo delta");
            var screenshot = Encoding.UTF8.GetBytes("print do mundo delta");
            await File.WriteAllBytesAsync(Path.Combine(worldPath, "level.dat"), levelDat, ct);
            await File.WriteAllBytesAsync(Path.Combine(screenshotsPath, "foto.png"), screenshot, ct);
            await File.WriteAllTextAsync(Path.Combine(configPath, "so-no-jogador.cfg"), "coisa do jogador", ct);

            var v2 = new ModpackVersion
            {
                ProjectId = projectId,
                ExternalVersionId = "2.0.0",
                Name = "Rede Nerd Delta 2.0.0",
                Files =
                [
                    ModpackFileFor("mods/rn-delta.jar", v2Jar, origin.UrlFor("/packs/rn-delta-v2.jar")),
                    ModpackFileFor("config/mod-delta.toml", configV2, origin.UrlFor("/packs/rn-delta-config-v2.toml")),
                ],
            };

            var updated = await instanceManager.UpdateAsync(instanceId, v2, ct);

            Assert.Equal("2.0.0", updated.Provenance.VersionId);
            Assert.False(string.IsNullOrWhiteSpace(updated.ManifestSha512));

            // The pack moved on to the new version...
            Assert.Equal(v2Jar, await File.ReadAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "rn-delta.jar"), ct));
            Assert.Equal(configV2, await File.ReadAllBytesAsync(Path.Combine(instancePath, ".minecraft", "config", "mod-delta.toml"), ct));

            // ...while everything that belonged to the player survived byte for byte.
            Assert.Equal(levelDat, await File.ReadAllBytesAsync(Path.Combine(worldPath, "level.dat"), ct));
            Assert.Equal(screenshot, await File.ReadAllBytesAsync(Path.Combine(screenshotsPath, "foto.png"), ct));
            Assert.Equal("coisa do jogador", await File.ReadAllTextAsync(Path.Combine(configPath, "so-no-jogador.cfg"), ct));

            // Nothing half-committed is left behind.
            Assert.False(Directory.Exists(Path.Combine(stagingRoot, instanceId + ".update")));
            Assert.False(Directory.Exists(Path.Combine(stagingRoot, instanceId + ".previous")));

            var report = await verifier.VerifyAsync(instanceId, ct);
            Assert.True(
                report.IsHealthy,
                string.Join("; ", report.Problems.Concat(report.Missing.Concat(report.Corrupt).Select(f => $"{f.Path}: {f.Verdict}"))));

            var manifestOnDisk = await instanceManager.GetAsync(instanceId, ct);
            Assert.NotNull(manifestOnDisk);
            Assert.Equal(updated.ManifestSha512, manifestOnDisk.ManifestSha512);
            Assert.Equal(updated.Files, manifestOnDisk.Files);
        }
        finally
        {
            DeleteIfExists(instancePath);
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".install"));
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".update"));
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".previous"));
        }
    }

    [Fact]
    public async Task Installing_a_mod_lands_it_in_the_game_directory_and_one_id_drives_every_operation()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();

        var services = fixture.Factory.Services;
        var hashService = services.GetRequiredService<IHashService>();
        var instanceManager = services.GetRequiredService<IInstanceManager>();
        var modManager = services.GetRequiredService<IModManager>();
        var planner = services.GetRequiredService<IDownloadPlanner>();

        var projectId = ModpackId.Create(ModpackSource.Network, "rn-omega");
        const string instanceName = "Rede Nerd Omega";
        var instanceId = InstanceIdFor(projectId, instanceName, hashService);
        var instancePath = Path.Combine(Directory.GetCurrentDirectory(), "instances", instanceId);
        var stagingRoot = Path.Combine(Directory.GetCurrentDirectory(), "staging");

        DeleteIfExists(instancePath);
        DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".install"));

        try
        {
            var packJar = Encoding.UTF8.GetBytes("rn-omega 1.0.0 — conteudo do pacote");
            origin.Add("/packs/rn-omega.jar", packJar);

            var version = new ModpackVersion
            {
                ProjectId = projectId,
                ExternalVersionId = "1.0.0",
                Name = instanceName,
                Files = [ModpackFileFor("mods/rn-omega.jar", packJar, origin.UrlFor("/packs/rn-omega.jar"))],
            };
            await instanceManager.InstallAsync(await planner.CreatePlanAsync(version, ct), instanceName, ct);

            // One more mod, fetched through the same engine as everything else downloads.
            var sodium = Encoding.UTF8.GetBytes("sodium 0.6.0 — conteudo do mod");
            origin.Add("/mods/sodium.jar", sodium);

            var installed = await modManager.InstallModAsync(
                instanceId,
                new ModInfo { Id = "sodium", Name = "Sodium", FilePath = "mods/sodium.jar" },
                origin.UrlFor("/mods/sodium.jar"),
                ct);

            Assert.Equal("mods/sodium.jar", installed.FilePath);
            Assert.Equal(sodium, await File.ReadAllBytesAsync(Path.Combine(instancePath, ".minecraft", "mods", "sodium.jar"), ct));

            var listed = (await modManager.ListModsAsync(instanceId, ct)).Single(m => m.Id == "sodium");
            Assert.True(listed.IsEnabled);
            Assert.Equal(Sha512Hex(sodium), listed.Sha512);
            Assert.Equal(sodium.Length, listed.FileSize);

            // The same id has to work on the file after every state change, including the
            // moment it is disabled and the name on disk changes.
            await modManager.DisableModAsync(instanceId, "sodium", ct);
            Assert.False(File.Exists(Path.Combine(instancePath, ".minecraft", "mods", "sodium.jar")));
            Assert.True(File.Exists(Path.Combine(instancePath, ".minecraft", "mods", "sodium.jar.disabled")));

            var disabled = (await modManager.ListModsAsync(instanceId, ct)).Single(m => m.Id == "sodium");
            Assert.False(disabled.IsEnabled);

            await modManager.EnableModAsync(instanceId, "sodium", ct);
            Assert.True(File.Exists(Path.Combine(instancePath, ".minecraft", "mods", "sodium.jar")));
            Assert.False(File.Exists(Path.Combine(instancePath, ".minecraft", "mods", "sodium.jar.disabled")));

            // A disabled mod is installed too, so removal answers to the same id either way.
            Assert.True(await modManager.RemoveModAsync(instanceId, "sodium", ct));
            Assert.DoesNotContain(await modManager.ListModsAsync(instanceId, ct), m => m.Id == "sodium");
        }
        finally
        {
            DeleteIfExists(instancePath);
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".install"));
            DeleteIfExists(Path.Combine(stagingRoot, instanceId + ".previous"));
        }
    }

    private static ModpackFile ModpackFileFor(string path, byte[] content, string url) =>
        new()
        {
            Path = path,
            DownloadUrl = url,
            Size = content.Length,
            Hashes = [FileHash.Create(HashAlgorithmKind.Sha512, Sha512Hex(content), isAuthoritative: true)],
            Source = ModpackSource.Network,
            IsRequired = true,
        };

    private static void DeleteIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static ManifestFileEntry ManifestEntryFor(string path, byte[] content, string url) =>
        new()
        {
            Path = path,
            Size = content.Length,
            Sha512 = Sha512Hex(content),
            IsProviderAuthoritative = true,
            Source = ModpackSource.Network,
            DownloadUrl = url,
            IsRequired = true,
        };

    private static string InstanceIdFor(ModpackId projectId, string instanceName, IHashService hashService)
    {
        var slug = string.Concat(instanceName
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            .Take(50))
            .ToLowerInvariant();

        var digest = hashService.ComputeSha256($"{projectId.Source}:{projectId.ExternalId}:{instanceName}");

        return $"{projectId.Source}-{slug}-{digest[..8]}";
    }

    private static SortedDictionary<string, string> SnapshotTree(string root)
    {
        var snapshot = new SortedDictionary<string, string>(StringComparer.Ordinal);

        if (!Directory.Exists(root))
        {
            return snapshot;
        }

        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            snapshot[relativePath] = Sha512Hex(File.ReadAllBytes(file));
        }

        return snapshot;
    }

    private static string Sha512Hex(byte[] content) =>
        Convert.ToHexStringLower(SHA512.HashData(content));
}
