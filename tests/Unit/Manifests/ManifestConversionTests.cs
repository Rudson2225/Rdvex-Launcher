using FluentAssertions;
using Rdvex.Domain.Modpacks;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Instances;

namespace Rdvex.UnitTests.Manifests;

public sealed class ManifestConversionTests
{
    private static readonly ManifestService Manifests = new();

    private static ModpackVersion Version(string versionId, string projectId = "rn-all-in-one") => new()
    {
        ProjectId = ModpackId.Create(ModpackSource.Network, projectId),
        ExternalVersionId = versionId,
        Name = versionId,
        MinecraftVersions = ["1.21.1"],
    };

    [Fact]
    public void Seeded_version_with_dots_produces_a_valid_catalogue_instance_id()
    {
        var manifest = ManifestConversion.ToLauncherManifest(
            Version("1.0.0"), "Rdvex All In One", Manifests);

        manifest.InstanceId.Should().Be("cat-network-rn-all-in-one-1-0-0");
        manifest.InstanceId.Should().NotContain(".");
        InstanceIdRule.IsValid(manifest.InstanceId).Should().BeTrue();
    }

    [Fact]
    public void Sanitizes_every_component_without_duplicated_or_edge_hyphens()
    {
        var manifest = ManifestConversion.ToLauncherManifest(
            Version(" 1..0 / beta ", "rn.all-in-one"), "Rdvex", Manifests);

        manifest.InstanceId.Should().Be("cat-network-rn-all-in-one-1-0-beta");
        InstanceIdRule.IsValid(manifest.InstanceId).Should().BeTrue();
    }

    [Fact]
    public void Long_instance_ids_are_truncated_deterministically_within_max_length()
    {
        var first = ManifestConversion.ToLauncherManifest(
            Version("1.0.0", new string('a', 80)), "Rdvex", Manifests);
        var second = ManifestConversion.ToLauncherManifest(
            Version("1.0.0", new string('a', 80)), "Rdvex", Manifests);

        first.InstanceId.Should().Be(second.InstanceId);
        first.InstanceId.Length.Should().BeLessThanOrEqualTo(InstanceIdRule.MaxLength);
        InstanceIdRule.IsValid(first.InstanceId).Should().BeTrue();
    }
}
