using System.Text.Json;
using FluentAssertions;
using Rdvex.Application.Modpacks;

namespace Rdvex.UnitTests.Manifests;

/// <summary>
/// Contract tests for the pack manifest wire format: the fixture is the
/// publisher-facing example, and each test isolates one hard rule so a failure
/// names the rule that broke.
/// </summary>
public sealed class PackManifestValidatorTests
{
    private const string ValidModUrl = "https://cdn.example.com/mods/sodium.jar";
    private const string ValidSha1 = "0123456789abcdef0123456789abcdef01234567";
    private const string ValidLoaderUrl = "https://meta.example.com/loader.json";

    [Fact]
    public void Valid_manifest_fixture_passes_validation()
    {
        var manifest = PackManifestJson.Deserialize(ReadFixture("valid_manifest.json"));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().BeEmpty();
        manifest.SchemaVersion.Should().Be(1);
        manifest.PackModLoader.Should().Be("fabric");
        manifest.PackModLoaderUrl.Should().Be(
            "https://meta.fabricmc.net/v2/versions/loader/0.16.9/1.21.1/server/json");
        manifest.Mods.Should().HaveCount(2);
    }

    [Fact]
    public void Config_is_preserved_as_raw_json()
    {
        var manifest = PackManifestJson.Deserialize(ReadFixture("valid_manifest.json"));

        manifest.Config.HasValue.Should().BeTrue();
        var config = manifest.Config.GetValueOrDefault();

        config.GetProperty("memoryMb").GetInt32().Should().Be(4096);
        config.GetProperty("jvmArgs").GetArrayLength().Should().Be(2);
        config.GetProperty("enabled").GetBoolean().Should().BeTrue();
        config.GetProperty("optional").ValueKind.Should().Be(JsonValueKind.Null);
        config.GetProperty("featureFlags").GetProperty("experimentalRendering").GetBoolean().Should().BeFalse();
        config.GetProperty("featureFlags").GetProperty("renderer").GetString().Should().Be("vulkan");
    }

    [Fact]
    public void Deserialization_is_case_insensitive()
    {
        const string json = """
            {
              "SCHEMAVERSION": 1,
              "PACKMODLOADER": "NeoForge",
              "PACKMODLOADERURL": "https://example.com/neoforge.json",
              "PACKMODLOADERHASH": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
              "MODS": [
                {
                  "NAME": "JEI",
                  "URL": "https://example.com/jei.jar",
                  "SHA1": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                }
              ]
            }
            """;

        var manifest = PackManifestJson.Deserialize(json);

        manifest.PackModLoader.Should().Be("NeoForge");
        manifest.PackModLoaderUrl.Should().Be("https://example.com/neoforge.json");
        manifest.Mods.Should().ContainSingle();
        manifest.Mods[0].Name.Should().Be("JEI");
        PackManifestValidator.Validate(manifest).Should().BeEmpty();
    }

    [Fact]
    public void Missing_schema_version_defaults_to_zero_and_is_rejected()
    {
        var manifest = PackManifestJson.Deserialize("""{ "packModLoader": "fabric" }""");

        var issues = PackManifestValidator.Validate(manifest);

        manifest.SchemaVersion.Should().Be(0);
        issues.Should().Contain(issue => issue.Code == PackManifestIssueCodes.SchemaUnsupported);
    }

    [Fact]
    public void Schema_version_zero_is_rejected()
    {
        var manifest = ValidManifest() with { SchemaVersion = 0 };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.SchemaUnsupported)
            .Which.Field.Should().Be("schemaVersion");
    }

    [Theory]
    [InlineData("forge")]
    [InlineData("quilt")]
    [InlineData("vanilla")]
    [InlineData("something-new")]
    public void Unsupported_loader_is_rejected(string loader)
    {
        var manifest = ValidManifest() with { PackModLoader = loader };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.LoaderUnsupported)
            .Which.Field.Should().Be("packModLoader");
    }

    [Fact]
    public void Missing_loader_is_rejected()
    {
        var manifest = ValidManifest() with { PackModLoader = "  " };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.LoaderMissing)
            .Which.Field.Should().Be("packModLoader");
    }

    [Theory]
    [InlineData("http://example.com/loader.json")]
    [InlineData("/loader.json")]
    [InlineData("example.com/loader.json")]
    [InlineData("not a url")]
    public void Loader_url_must_be_absolute_https(string url)
    {
        var manifest = ValidManifest() with { PackModLoaderUrl = url };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.LoaderUrlInvalid)
            .Which.Field.Should().Be("packModLoaderURL");
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef01234567")] // SHA-1
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567")] // SHA-1 uppercase
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")] // SHA-256
    public void Loader_hash_accepts_sha1_or_sha256(string hash)
    {
        var manifest = ValidManifest() with { PackModLoaderHash = hash };

        PackManifestValidator.Validate(manifest).Should().BeEmpty();
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456")] // 39 chars
    [InlineData("0123456789abcdef0123456789abcdef012345678")] // 41 chars
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")] // 40 non-hex
    public void Loader_hash_must_be_40_or_64_hex(string hash)
    {
        var manifest = ValidManifest() with { PackModLoaderHash = hash };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.LoaderHashInvalid)
            .Which.Field.Should().Be("packModLoaderHash");
    }

    [Fact]
    public void Missing_loader_hash_is_rejected()
    {
        var manifest = ValidManifest() with { PackModLoaderHash = null };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.LoaderHashMissing)
            .Which.Field.Should().Be("packModLoaderHash");
    }

    [Fact]
    public void Mods_must_not_be_empty()
    {
        var manifest = ValidManifest() with { Mods = [] };

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModsEmpty)
            .Which.Field.Should().Be("mods");
    }

    [Fact]
    public void Mod_name_must_not_be_empty()
    {
        var manifest = ManifestWith(Mod(name: " "));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModNameMissing)
            .Which.Field.Should().Be("mods[0].name");
    }

    [Theory]
    [InlineData("http://example.com/mod.jar")]
    [InlineData("/mod.jar")]
    [InlineData("not a url")]
    public void Mod_url_must_be_absolute_https(string url)
    {
        var manifest = ManifestWith(Mod(url: url));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModUrlInvalid)
            .Which.Field.Should().Be("mods[0].url");
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456")] // 39 chars
    [InlineData("0123456789abcdef0123456789abcdef012345678")] // 41 chars
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")] // 40 non-hex
    public void Mod_sha1_must_be_40_hex(string sha1)
    {
        var manifest = ManifestWith(Mod(sha1: sha1));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModSha1Invalid)
            .Which.Field.Should().Be("mods[0].sha1");
    }

    [Fact]
    public void Missing_mod_sha1_is_rejected()
    {
        var manifest = ManifestWith(Mod(sha1: null));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModSha1Missing)
            .Which.Field.Should().Be("mods[0].sha1");
    }

    [Fact]
    public void Duplicate_mods_with_same_url_and_sha1_are_rejected()
    {
        var manifest = ManifestWith(Mod(name: "Sodium"), Mod(name: "Sodium copy"));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModDuplicate)
            .Which.Field.Should().Be("mods[1]");
    }

    [Fact]
    public void Duplicate_detection_ignores_case_and_surrounding_whitespace()
    {
        var manifest = ManifestWith(
            Mod(name: "Sodium"),
            Mod(name: "Sodium copy", url: $" {ValidModUrl.ToUpperInvariant()} ", sha1: $" {ValidSha1.ToUpperInvariant()} "));

        var issues = PackManifestValidator.Validate(manifest);

        issues.Should().ContainSingle(issue => issue.Code == PackManifestIssueCodes.ModDuplicate)
            .Which.Field.Should().Be("mods[1]");
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"schemaVersion\": 1, ")]
    [InlineData("null")]
    public void Malformed_json_throws_JsonException(string json)
    {
        Action act = () => PackManifestJson.Deserialize(json);

        act.Should().Throw<JsonException>();
    }

    private static string ReadFixture(string fileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Manifests", "fixtures", fileName));

    private static PackManifestDto ValidManifest() => new()
    {
        SchemaVersion = 1,
        PackModLoader = "fabric",
        PackModLoaderUrl = ValidLoaderUrl,
        PackModLoaderHash = ValidSha1,
        Mods =
        [
            Mod(name: "Sodium"),
            Mod(
                name: "Lithium",
                url: "https://cdn.example.com/mods/lithium.jar",
                sha1: "2222222222222222222222222222222222222222"),
        ],
    };

    private static PackManifestDto ManifestWith(params PackModDto[] mods) =>
        ValidManifest() with { Mods = mods };

    private static PackModDto Mod(
        string? name = "Sodium",
        string? url = ValidModUrl,
        string? sha1 = ValidSha1) =>
        new()
        {
            Name = name,
            Url = url,
            Sha1 = sha1,
        };
}
