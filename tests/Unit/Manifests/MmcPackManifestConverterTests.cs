using System.Text.Json;
using FluentAssertions;
using Rdvex.Application.Modpacks;

namespace Rdvex.UnitTests.Manifests;

/// <summary>
/// Contract tests for the MultiMC/Prism <c>mmc-pack.json</c> converter. The
/// format only carries loader/version components, so these tests check the
/// loader mapping, the canonical URL and the issues that strict validation
/// must still see.
/// </summary>
public sealed class MmcPackManifestConverterTests
{
    [Fact]
    public void Fabric_mmcpack_maps_components_but_strict_validation_needs_the_hash()
    {
        var result = MmcPackManifestConverter.Convert("""
            {
              "formatVersion": 1,
              "components": [
                { "uid": "net.minecraft", "version": "1.21.1" },
                { "uid": "net.fabricmc.fabric-loader", "version": "0.16.5" }
              ]
            }
            """);

        result.Manifest.SchemaVersion.Should().Be(1);
        result.Manifest.PackModLoader.Should().Be("fabric");
        result.Manifest.PackModLoaderUrl.Should().Be(
            "https://meta.fabricmc.net/v2/versions/loader/0.16.5");
        result.Manifest.PackModLoaderHash.Should().BeNull();
        result.Manifest.Mods.Should().BeEmpty();

        var config = result.Manifest.Config.GetValueOrDefault();
        config.GetProperty("minecraftVersion").GetString().Should().Be("1.21.1");
        config.GetProperty("loaderVersion").GetString().Should().Be("0.16.5");

        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.LoaderHashUnresolved);

        // No digest and no file list come from this format, so the strict
        // manifest contract still rejects the result on those two rules only.
        PackManifestValidator.Validate(result.Manifest).Select(issue => issue.Code)
            .Should().BeEquivalentTo(
            [
                PackManifestIssueCodes.LoaderHashMissing,
                PackManifestIssueCodes.ModsEmpty,
            ]);
    }

    [Fact]
    public void NeoForge_mmcpack_uses_the_maven_installer_url()
    {
        var result = MmcPackManifestConverter.Convert("""
            {
              "components": [
                { "uid": "net.minecraft", "version": "1.21.1" },
                { "uid": "net.neoforged", "version": "21.1.80" }
              ]
            }
            """);

        result.Manifest.PackModLoader.Should().Be("neoforge");
        result.Manifest.PackModLoaderUrl.Should().Be(
            "https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.80/neoforge-21.1.80-installer.jar");
        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.LoaderHashUnresolved);
    }

    [Fact]
    public void Missing_loader_component_reports_an_unsupported_loader()
    {
        var result = MmcPackManifestConverter.Convert("""
            {
              "components": [
                { "uid": "net.minecraft", "version": "1.21.1" }
              ]
            }
            """);

        result.Manifest.PackModLoader.Should().BeNull();
        result.Manifest.PackModLoaderUrl.Should().BeNull();
        result.Issues.Should().ContainSingle()
            .Which.Code.Should().Be(PackManifestIssueCodes.LoaderUnsupported);
    }

    [Fact]
    public void Quilt_component_is_reported_as_an_unsupported_loader()
    {
        var result = MmcPackManifestConverter.Convert("""
            {
              "components": [
                { "uid": "net.minecraft", "version": "1.21.1" },
                { "uid": "org.quiltmc.quilt-loader", "version": "0.27.0" }
              ]
            }
            """);

        result.Manifest.PackModLoader.Should().BeNull();
        result.Issues.Should().ContainSingle()
            .Which.Code.Should().Be(PackManifestIssueCodes.LoaderUnsupported);
    }

    [Fact]
    public void Missing_minecraft_component_is_reported_but_conversion_succeeds()
    {
        var result = MmcPackManifestConverter.Convert("""
            {
              "components": [
                { "uid": "net.fabricmc.fabric-loader", "version": "0.16.5" }
              ]
            }
            """);

        result.Manifest.PackModLoader.Should().Be("fabric");
        result.Manifest.PackModLoaderUrl.Should().Be(
            "https://meta.fabricmc.net/v2/versions/loader/0.16.5");
        result.Issues.Should().ContainSingle(issue =>
            issue.Code == PackManifestIssueCodes.MinecraftVersionMissing);

        var config = result.Manifest.Config.GetValueOrDefault();
        config.TryGetProperty("minecraftVersion", out _).Should().BeFalse();
        config.GetProperty("loaderVersion").GetString().Should().Be("0.16.5");
    }

    [Fact]
    public void Malformed_json_throws_JsonException()
    {
        Action act = () => MmcPackManifestConverter.Convert("""{ "components": [""");

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Json_root_that_is_not_an_object_throws_InvalidDataException()
    {
        Action act = () => MmcPackManifestConverter.Convert("[]");

        act.Should().Throw<InvalidDataException>();
    }
}
