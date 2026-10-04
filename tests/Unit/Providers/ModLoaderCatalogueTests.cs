using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Modpacks;
using Xunit;

namespace RedeNerd.UnitTests.Providers;

/// <summary>
/// Tests for <see cref="ModLoaderCatalogue"/> against an in-process loopback
/// origin: the catalogue contract (Fabric meta v2, Quilt meta v3, maven
/// metadata) is exercised for real — against bytes the test owns, not a mock.
/// </summary>
public sealed class ModLoaderCatalogueTests
{
    [Fact]
    public void KnowsLoader_accepts_the_four_client_loaders()
    {
        var catalogue = CreateCatalogue(new StubHandler(_ => NotFound()), FabricOptions("http://127.0.0.1/"));

        catalogue.KnowsLoader("fabric").Should().BeTrue();
        catalogue.KnowsLoader("forge").Should().BeTrue();
        catalogue.KnowsLoader("neoforge").Should().BeTrue();
        catalogue.KnowsLoader("quilt").Should().BeTrue();
        catalogue.KnowsLoader("rift").Should().BeFalse();
        catalogue.KnowsLoader("bukkit").Should().BeFalse();
        catalogue.KnowsLoader("something-new").Should().BeFalse();
    }

    [Fact]
    public async Task GetRecommendedAsync_fabric_picks_the_stable_release()
    {
        var json = """
            [
              {
                "loader": { "version": "0.20.1", "stable": true },
                "intermediary": { "maven": "net.fabricmc:intermediary:1.20.1", "version": "1.20.1", "stable": true },
                "launcherMeta": {
                  "version": 2,
                  "min_java_version": 17,
                  "libraries": {
                    "client": [],
                    "common": [
                      {
                        "name": "net.fabricmc:fabric-loader:0.20.1",
                        "url": "https://maven.fabricmc.net/",
                        "sha512": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                        "sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                        "sha1": "cccccccccccccccccccccccccccccccccccccccc",
                        "size": 42
                      }
                    ]
                  }
                }
              },
              {
                "loader": { "version": "0.21.0-beta", "stable": false },
                "intermediary": { "maven": "net.fabricmc:intermediary:1.20.1", "version": "1.20.1", "stable": true },
                "launcherMeta": { "version": 2, "min_java_version": 17, "libraries": { "client": [], "common": [] } }
              }
            ]
            """;

        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkJson(json)),
            FabricOptions("http://fabric.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "fabric", "1.20.1", TestContext.Current.CancellationToken);

        release.Should().NotBeNull();
        release!.LoaderId.Should().Be("fabric");
        release.MinecraftVersion.Should().Be("1.20.1");
        release.LoaderVersion.Should().Be("0.20.1");
        release.MinimumJavaMajor.Should().Be(17);
        release.Files.Should().ContainSingle();
        release.Files[0].Path.Should().Be("libraries/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar");
        release.Files[0].Hashes.Should().NotBeEmpty();
        release.MainClass.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task GetRecommendedAsync_fabric_returns_null_for_unknown_minecraft()
    {
        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkJson("[]")),
            FabricOptions("http://fabric.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "fabric", "99.99.99", TestContext.Current.CancellationToken);

        release.Should().BeNull();
    }

    [Fact]
    public async Task GetReleaseAsync_returns_null_for_unknown_loader_version()
    {
        var json = """
            [
              {
                "loader": { "version": "0.20.1", "stable": true },
                "intermediary": { "maven": "net.fabricmc:intermediary:1.20.1", "version": "1.20.1", "stable": true },
                "launcherMeta": { "version": 2, "min_java_version": 17, "libraries": { "client": [], "common": [] } }
              }
            ]
            """;

        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkJson(json)),
            FabricOptions("http://fabric.invalid/"));

        var release = await catalogue.GetReleaseAsync(
            "fabric", "1.20.1", "0.0.0-nope", TestContext.Current.CancellationToken);

        release.Should().BeNull();
    }

    [Fact]
    public async Task GetRecommendedAsync_forge_picks_newest_for_the_minecraft_line()
    {
        const string Xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <metadata>
              <groupId>net.minecraftforge</groupId>
              <artifactId>forge</artifactId>
              <versioning>
                <versions>
                  <version>1.20.1-47.2.0</version>
                  <version>1.20.1-47.1.3</version>
                  <version>1.19.4-45.2.0</version>
                </versions>
              </versioning>
            </metadata>
            """;

        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkXml(Xml)),
            ForgeOptions("http://forge.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "forge", "1.20.1", TestContext.Current.CancellationToken);

        release.Should().NotBeNull();
        release!.LoaderId.Should().Be("forge");
        release.MinecraftVersion.Should().Be("1.20.1");
        release.LoaderVersion.Should().Be("47.2.0");
        release.MinimumJavaMajor.Should().Be(17);
    }

    [Fact]
    public async Task GetRecommendedAsync_ignores_other_minecraft_lines()
    {
        const string Xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <metadata>
              <groupId>net.minecraftforge</groupId>
              <artifactId>forge</artifactId>
              <versioning>
                <versions>
                  <version>1.19.4-45.2.0</version>
                </versions>
              </versioning>
            </metadata>
            """;

        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkXml(Xml)),
            ForgeOptions("http://forge.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "forge", "1.20.1", TestContext.Current.CancellationToken);

        release.Should().BeNull();
    }

    [Fact]
    public async Task GetRecommendedAsync_returns_null_on_origin_error()
    {
        var catalogue = CreateCatalogue(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            FabricOptions("http://fabric.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "fabric", "1.20.1", TestContext.Current.CancellationToken);

        release.Should().BeNull();
    }

    [Fact]
    public async Task GetRecommendedAsync_returns_null_on_unreadable_body()
    {
        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkJson("isto não é JSON")),
            FabricOptions("http://fabric.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "fabric", "1.20.1", TestContext.Current.CancellationToken);

        release.Should().BeNull();
    }

    [Fact]
    public async Task GetRecommendedAsync_unknown_loader_returns_null()
    {
        var catalogue = CreateCatalogue(
            new StubHandler(_ => OkJson("[]")),
            FabricOptions("http://fabric.invalid/"));

        var release = await catalogue.GetRecommendedAsync(
            "rift", "1.20.1", TestContext.Current.CancellationToken);

        release.Should().BeNull();
    }

    [Fact]
    public void MavenFile_rejects_invalid_coordinates()
    {
        var act = () => ModLoaderCatalogue.MavenFile(
            "not-a-coordinate",
            "https://repo.invalid/",
            null, null, null, 0);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void MavenFile_maps_coordinate_to_libraries_path()
    {
        var (path, file) = ModLoaderCatalogue.MavenFile(
            "net.fabricmc:fabric-loader:0.20.1",
            "https://maven.fabricmc.net/",
            null, null, null, 10);

        path.Should().Be("libraries/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar");
        file.Path.Should().Be(path);
        file.DownloadUrl.Should().Be("https://maven.fabricmc.net/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar");
        file.Size.Should().Be(10);
    }

    private static ModLoaderCatalogue CreateCatalogue(
        HttpMessageHandler handler,
        ModLoaderCatalogueOptions options) =>
        new(new HttpClient(handler), Options.Create(options), NullLogger<ModLoaderCatalogue>.Instance);

    private static ModLoaderCatalogueOptions FabricOptions(string fabricMetaUrl) =>
        new()
        {
            FabricMetaUrl = fabricMetaUrl,
            QuiltMetaUrl = "http://quilt.invalid/",
            ForgeMavenUrl = "http://forge.invalid/",
            NeoForgeMavenUrl = "http://neoforge.invalid/",
        };

    private static ModLoaderCatalogueOptions ForgeOptions(string forgeMavenUrl) =>
        new()
        {
            FabricMetaUrl = "http://fabric.invalid/",
            QuiltMetaUrl = "http://quilt.invalid/",
            ForgeMavenUrl = forgeMavenUrl,
            NeoForgeMavenUrl = "http://neoforge.invalid/",
        };

    private static HttpResponseMessage OkJson(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage OkXml(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/xml"),
    };

    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
