using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;
using Rdvex.Application.Modpacks;

namespace Rdvex.UnitTests.Manifests;

/// <summary>
/// Contract tests for the Modrinth <c>.mrpack</c> converter. Archives are built
/// in memory so no binary fixture is committed, and every test names the source
/// field or mapping rule it exercises.
/// </summary>
public sealed class MrpackManifestConverterTests
{
    private const string SodiumSha1 = "1111111111111111111111111111111111111111";
    private const string LithiumSha1 = "2222222222222222222222222222222222222222";
    private const string SodiumUrl = "https://cdn.modrinth.com/data/AANobbMI/versions/abc/sodium.jar";
    private const string LithiumUrl = "https://cdn.modrinth.com/data/gvQqBUqZ/versions/def/lithium.jar";

    [Fact]
    public void Fabric_mrpack_maps_mods_loader_url_and_config()
    {
        const string index = """
            {
              "formatVersion": 1,
              "name": "Fabric Pack",
              "dependencies": {
                "minecraft": "1.21.1",
                "fabric-loader": "0.16.5"
              },
              "files": [
                {
                  "path": "mods/sodium.jar",
                  "hashes": { "sha1": "1111111111111111111111111111111111111111" },
                  "downloads": ["https://cdn.modrinth.com/data/AANobbMI/versions/abc/sodium.jar"],
                  "env": { "client": "required" }
                },
                {
                  "path": "mods/lithium.jar",
                  "hashes": { "sha1": "2222222222222222222222222222222222222222" },
                  "downloads": ["https://cdn.modrinth.com/data/gvQqBUqZ/versions/def/lithium.jar"],
                  "env": { "client": "optional" }
                }
              ]
            }
            """;

        using var stream = Mrpack(index);

        var result = MrpackManifestConverter.Convert(stream);

        result.Manifest.SchemaVersion.Should().Be(1);
        result.Manifest.PackModLoader.Should().Be("fabric");
        result.Manifest.PackModLoaderUrl.Should().Be(
            "https://meta.fabricmc.net/v2/versions/loader/0.16.5");
        result.Manifest.PackModLoaderHash.Should().BeNull();
        result.Manifest.Mods.Should().HaveCount(2);
        result.Manifest.Mods[0].Should().Be(new PackModDto
        {
            Name = "sodium.jar",
            Url = SodiumUrl,
            Sha1 = SodiumSha1,
        });
        result.Manifest.Mods[1].Should().Be(new PackModDto
        {
            Name = "lithium.jar",
            Url = LithiumUrl,
            Sha1 = LithiumSha1,
        });

        var config = result.Manifest.Config.GetValueOrDefault();
        config.GetProperty("packName").GetString().Should().Be("Fabric Pack");
        config.GetProperty("minecraftVersion").GetString().Should().Be("1.21.1");
        config.GetProperty("loaderVersion").GetString().Should().Be("0.16.5");

        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.LoaderHashUnresolved);

        // The mrpack format carries no loader digest: the converted manifest is
        // structurally complete but strict validation still refuses it.
        PackManifestValidator.Validate(result.Manifest).Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.LoaderHashMissing);
    }

    [Fact]
    public void NeoForge_mrpack_uses_the_maven_installer_url()
    {
        using var stream = Mrpack("""
            {
              "formatVersion": 1,
              "dependencies": {
                "minecraft": "1.21.1",
                "neoforge": "21.1.80"
              },
              "files": [
                {
                  "path": "mods/jei.jar",
                  "hashes": { "sha1": "3333333333333333333333333333333333333333" },
                  "downloads": ["https://cdn.modrinth.com/data/jei.jar"]
                }
              ]
            }
            """);

        var result = MrpackManifestConverter.Convert(stream);

        result.Manifest.PackModLoader.Should().Be("neoforge");
        result.Manifest.PackModLoaderUrl.Should().Be(
            "https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.80/neoforge-21.1.80-installer.jar");
        result.Manifest.PackModLoaderHash.Should().BeNull();
        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.LoaderHashUnresolved);

        var config = result.Manifest.Config.GetValueOrDefault();
        config.GetProperty("minecraftVersion").GetString().Should().Be("1.21.1");
        config.GetProperty("loaderVersion").GetString().Should().Be("21.1.80");
    }

    [Fact]
    public void Forge_mrpack_reports_an_unsupported_loader_and_leaves_it_empty()
    {
        using var stream = Mrpack("""
            {
              "formatVersion": 1,
              "dependencies": {
                "minecraft": "1.20.1",
                "forge": "47.1.0"
              },
              "files": [
                {
                  "path": "mods/jei.jar",
                  "hashes": { "sha1": "3333333333333333333333333333333333333333" },
                  "downloads": ["https://cdn.modrinth.com/data/jei.jar"]
                }
              ]
            }
            """);

        var result = MrpackManifestConverter.Convert(stream);

        result.Manifest.PackModLoader.Should().BeNull();
        result.Manifest.PackModLoaderUrl.Should().BeNull();
        result.Manifest.PackModLoaderHash.Should().BeNull();
        result.Manifest.Mods.Should().ContainSingle();
        result.Issues.Should().ContainSingle()
            .Which.Code.Should().Be(PackManifestIssueCodes.LoaderUnsupported);
    }

    [Fact]
    public void Invalid_zip_throws_InvalidDataException()
    {
        using var stream = new MemoryStream([1, 2, 3, 4]);

        Action act = () => MrpackManifestConverter.Convert(stream);

        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Archive_without_modrinth_index_throws_InvalidDataException()
    {
        using var stream = Zip(("overrides/config/options.txt", "fov:0"));

        Action act = () => MrpackManifestConverter.Convert(stream);

        act.Should().Throw<InvalidDataException>()
            .WithMessage("*modrinth.index.json*");
    }

    [Fact]
    public void Malformed_index_json_throws_JsonException()
    {
        using var stream = Mrpack("""{ "formatVersion": 1, """);

        Action act = () => MrpackManifestConverter.Convert(stream);

        act.Should().Throw<JsonException>();
    }

    [Theory]
    [InlineData("""{ "dependencies": { "minecraft": "1.21.1", "fabric-loader": "0.16.5" } }""")]
    [InlineData("""{ "formatVersion": 2 }""")]
    [InlineData("""{ "formatVersion": "1" }""")]
    public void Unsupported_format_version_throws_InvalidDataException(string index)
    {
        using var stream = Mrpack(index);

        Action act = () => MrpackManifestConverter.Convert(stream);

        act.Should().Throw<InvalidDataException>()
            .WithMessage("*formatVersion*");
    }

    [Fact]
    public void File_without_downloads_is_reported_and_omitted()
    {
        using var stream = Mrpack("""
            {
              "formatVersion": 1,
              "dependencies": { "minecraft": "1.21.1", "fabric-loader": "0.16.5" },
              "files": [
                {
                  "path": "mods/sodium.jar",
                  "hashes": { "sha1": "1111111111111111111111111111111111111111" }
                }
              ]
            }
            """);

        var result = MrpackManifestConverter.Convert(stream);

        result.Manifest.Mods.Should().BeEmpty();
        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.FileDownloadsMissing
            && issue.Field == "files[0].downloads");
    }

    [Fact]
    public void File_without_sha1_is_reported_and_omitted()
    {
        using var stream = Mrpack("""
            {
              "formatVersion": 1,
              "dependencies": { "minecraft": "1.21.1", "fabric-loader": "0.16.5" },
              "files": [
                {
                  "path": "mods/sodium.jar",
                  "hashes": { "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" },
                  "downloads": ["https://cdn.modrinth.com/data/sodium.jar"]
                }
              ]
            }
            """);

        var result = MrpackManifestConverter.Convert(stream);

        result.Manifest.Mods.Should().BeEmpty();
        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.FileSha1Missing
            && issue.Field == "files[0].hashes.sha1");
    }

    [Fact]
    public void Files_unsupported_for_the_client_are_skipped()
    {
        using var stream = Mrpack("""
            {
              "formatVersion": 1,
              "dependencies": { "minecraft": "1.21.1", "fabric-loader": "0.16.5" },
              "files": [
                {
                  "path": "mods/server-only.jar",
                  "hashes": { "sha1": "1111111111111111111111111111111111111111" },
                  "downloads": ["https://cdn.modrinth.com/data/server-only.jar"],
                  "env": { "client": "unsupported", "server": "required" }
                },
                {
                  "path": "mods/sodium.jar",
                  "hashes": { "sha1": "1111111111111111111111111111111111111111" },
                  "downloads": ["https://cdn.modrinth.com/data/sodium.jar"],
                  "env": { "client": "required" }
                }
              ]
            }
            """);

        var result = MrpackManifestConverter.Convert(stream);

        result.Manifest.Mods.Should().ContainSingle()
            .Which.Name.Should().Be("sodium.jar");
        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.LoaderHashUnresolved);
    }

    private static MemoryStream Mrpack(string indexJson) =>
        Zip(("modrinth.index.json", indexJson));

    private static MemoryStream Zip(params (string Path, string Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }
}
