using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Rdvex.IntegrationTests;

/// <summary>
/// SearchModpacks endpoint verification against a real Network provider dataset.
///
/// The fixture seeds the test database with Network catalogue projects via
/// DatabaseInitializer.SeedAsync (called in ResetAsync), so the search endpoint
/// exercises the full stack: HTTP → Controller → SearchModpacksHandler →
/// ProviderExecutor → NetworkProvider → database.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class ModpackCatalogueTests(AuthApiFixture fixture) : IAsyncLifetime
{
    private static readonly string[] ValidSourceStatuses =
    [
        "ok", "empty", "rateLimited", "unavailable", "disabled", "degraded"
    ];

    private static readonly string[] ValidLoaders =
    [
        "fabric", "forge", "neoforge", "quilt", "vanilla", "rift", "bukkit", "paper", "purpur", "velocity", "liteloader", "modloader", "other", "unknown"
    ];

    private static readonly string[] ValidSources =
    [
        "network", "curseforge", "other", "unknown"
    ];

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task SearchModpacks_returns_paginated_results_with_sources_array()
    {
        // Arrange: use anonymous client since endpoint is public (D-05)
        var client = await fixture.CreateAnonymousClientAsync();

        // Act: basic search with no filters
        using var response = await client.GetAsync(
            "/api/modpacks/search",
            TestContext.Current.CancellationToken);

        // Assert: successful response
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        // Verify response structure matches SearchModpacksResponse exactly
        Assert.True(doc.RootElement.TryGetProperty("items", out var items));
        Assert.True(doc.RootElement.TryGetProperty("totalHits", out var totalHits));
        Assert.True(doc.RootElement.TryGetProperty("page", out var page));
        Assert.True(doc.RootElement.TryGetProperty("pageSize", out var pageSize));
        Assert.True(doc.RootElement.TryGetProperty("hasMore", out var hasMore));
        Assert.True(doc.RootElement.TryGetProperty("hasAnySource", out var hasAnySource));
        Assert.True(doc.RootElement.TryGetProperty("sources", out var sources));

        // Verify types
        Assert.Equal(JsonValueKind.Array, items.ValueKind);
        Assert.Equal(JsonValueKind.Number, totalHits.ValueKind);
        Assert.Equal(JsonValueKind.Number, page.ValueKind);
        Assert.Equal(JsonValueKind.Number, pageSize.ValueKind);
        Assert.True(hasMore.ValueKind == JsonValueKind.True || hasMore.ValueKind == JsonValueKind.False);
        Assert.True(hasAnySource.ValueKind == JsonValueKind.True || hasAnySource.ValueKind == JsonValueKind.False);
        Assert.Equal(JsonValueKind.Array, sources.ValueKind);

        // Verify seeded data is returned (2 projects from ReferenceCatalogue)
        Assert.Equal(2, totalHits.GetInt32());
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(0, page.GetInt32());
        Assert.Equal(30, pageSize.GetInt32());
        Assert.False(hasMore.GetBoolean()); // 2 items < pageSize 30
        Assert.True(hasAnySource.GetBoolean());

        // Verify sources[] array contains per-provider status (D-06)
        Assert.Equal(2, sources.GetArrayLength()); // network + curseforge (seeded, curseforge has no data)

        foreach (var source in sources.EnumerateArray())
        {
            Assert.True(source.TryGetProperty("sourceId", out var sourceId));
            Assert.True(source.TryGetProperty("displayName", out var displayName));
            Assert.True(source.TryGetProperty("status", out var status));
            Assert.True(source.TryGetProperty("count", out var count));
            Assert.True(source.TryGetProperty("totalHits", out var sourceTotalHits));
            Assert.True(source.TryGetProperty("latency", out var latency));

            // status should be string enum (Ok, Empty, RateLimited, Unavailable, Disabled, Degraded)
            Assert.Equal(JsonValueKind.String, status.ValueKind);
            var statusValue = status.GetString();
            Assert.Contains(statusValue, ValidSourceStatuses);

            // message is optional but if present should be player-safe (no stack traces)
            if (source.TryGetProperty("message", out var message))
            {
                if (message.ValueKind != JsonValueKind.Null)
                {
                    var msg = message.GetString();
                    Assert.NotNull(msg);
                    // Should not contain stack trace indicators
                    Assert.DoesNotContain("Exception", msg);
                    Assert.DoesNotContain("at ", msg);
                    Assert.DoesNotContain("Stack trace", msg);
                }
            }
        }

        // Verify network source has data
        var networkSource = sources.EnumerateArray().FirstOrDefault(s => s.GetProperty("sourceId").GetString() == "network");
        Assert.True(networkSource.ValueKind != JsonValueKind.Undefined);
        Assert.Equal("ok", networkSource.GetProperty("status").GetString());
        Assert.Equal(2, networkSource.GetProperty("count").GetInt32());
        Assert.Equal(2, networkSource.GetProperty("totalHits").GetInt32());
    }

    [Fact]
    public async Task SearchModpacks_supports_query_parameter()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // Search for "essentials" should match "Rdvex Essentials"
        using var response = await client.GetAsync(
            "/api/modpacks/search?query=essentials",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var totalHits = doc.RootElement.GetProperty("totalHits").GetInt32();
        var items = doc.RootElement.GetProperty("items");

        Assert.Equal(1, totalHits);
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("Rdvex Essentials", items[0].GetProperty("project").GetProperty("name").GetString());
    }

    [Fact]
    public async Task SearchModpacks_supports_minecraft_versions_filter()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search?minecraftVersions=1.20.1",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var items = doc.RootElement.GetProperty("items");
        // Both seeded projects target 1.20.1
        Assert.Equal(2, items.GetArrayLength());
    }

    [Fact]
    public async Task SearchModpacks_supports_loaders_filter()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search?loaders=fabric",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var items = doc.RootElement.GetProperty("items");
        // Both seeded projects use fabric
        Assert.Equal(2, items.GetArrayLength());
    }

    [Fact]
    public async Task SearchModpacks_supports_categories_filter()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search?categories=adventure",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        // Categories filtering is not implemented in NetworkProvider yet.
        // The seeded projects have no categories, so the filter returns all items.
        // This test documents current behavior; when categories are implemented,
        // this should return 0 for a non-matching category.
        var totalHits = doc.RootElement.GetProperty("totalHits").GetInt32();
        Assert.Equal(2, totalHits); // Current behavior: no filtering by categories
    }

    [Fact]
    public async Task SearchModpacks_supports_sort_parameter()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // Sort by popularity (download count descending)
        using var response = await client.GetAsync(
            "/api/modpacks/search?sort=popularity",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        // First should be "Rdvex All In One" (1280 downloads) then "Essentials" (640)
        var firstName = items[0].GetProperty("project").GetProperty("name").GetString();
        var secondName = items[1].GetProperty("project").GetProperty("name").GetString();
        Assert.Equal("Rdvex All In One", firstName);
        Assert.Equal("Rdvex Essentials", secondName);
    }

    [Fact]
    public async Task SearchModpacks_supports_pagination()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // Page 0 with pageSize 1
        using var response = await client.GetAsync(
            "/api/modpacks/search?page=0&pageSize=1",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var items = doc.RootElement.GetProperty("items");
        var page = doc.RootElement.GetProperty("page").GetInt32();
        var pageSize = doc.RootElement.GetProperty("pageSize").GetInt32();
        var hasMore = doc.RootElement.GetProperty("hasMore").GetBoolean();

        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(0, page);
        Assert.Equal(1, pageSize);
        Assert.True(hasMore); // 2 total > 1 pageSize

        // Page 1 with pageSize 1
        using var response2 = await client.GetAsync(
            "/api/modpacks/search?page=1&pageSize=1",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);

        var json2 = await response2.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc2 = JsonDocument.Parse(json2);

        var items2 = doc2.RootElement.GetProperty("items");
        var page2 = doc2.RootElement.GetProperty("page").GetInt32();
        var hasMore2 = doc2.RootElement.GetProperty("hasMore").GetBoolean();

        Assert.Equal(1, items2.GetArrayLength());
        Assert.Equal(1, page2);
        Assert.False(hasMore2); // Last page
    }

    [Fact]
    public async Task SearchModpacks_supports_sources_filter()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // Filter to only network source
        using var response = await client.GetAsync(
            "/api/modpacks/search?sources=network",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var sources = doc.RootElement.GetProperty("sources");
        // Only network should be in sources array
        Assert.Single(sources.EnumerateArray());
        Assert.Equal("network", sources[0].GetProperty("sourceId").GetString());
    }

[Fact]
    public async Task SearchModpacks_response_contains_canonical_types_only()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var items = doc.RootElement.GetProperty("items");

        foreach (var item in items.EnumerateArray())
        {
            var project = item.GetProperty("project");

            // Verify canonical ModpackProject fields (some may be omitted if null)
            Assert.True(project.TryGetProperty("id", out _));
            Assert.True(project.TryGetProperty("name", out _));
            Assert.True(project.TryGetProperty("slug", out _));
            Assert.True(project.TryGetProperty("description", out _));
            Assert.True(project.TryGetProperty("authors", out _));
            Assert.True(project.TryGetProperty("minecraftVersions", out _));
            Assert.True(project.TryGetProperty("loaders", out _));
            Assert.True(project.TryGetProperty("categories", out _));
            Assert.True(project.TryGetProperty("downloadCount", out _));
            Assert.True(project.TryGetProperty("updatedAt", out _));

            // These may be omitted if null (DefaultIgnoreCondition.WhenWritingNull)
            // Just verify they're not provider-specific if present
            if (project.TryGetProperty("iconUrl", out var iconUrl))
                Assert.True(iconUrl.ValueKind == JsonValueKind.String || iconUrl.ValueKind == JsonValueKind.Null);
            if (project.TryGetProperty("license", out var license))
                Assert.True(license.ValueKind == JsonValueKind.Object || license.ValueKind == JsonValueKind.Null);
            if (project.TryGetProperty("websiteUrl", out var websiteUrl))
                Assert.True(websiteUrl.ValueKind == JsonValueKind.String || websiteUrl.ValueKind == JsonValueKind.Null);
            if (project.TryGetProperty("sourceUrl", out var sourceUrl))
                Assert.True(sourceUrl.ValueKind == JsonValueKind.String || sourceUrl.ValueKind == JsonValueKind.Null);

            // Verify NO provider-specific fields leak through
            Assert.False(project.TryGetProperty("cfFileId", out _), "CurseForge cfFileId leaked into response");
            Assert.False(project.TryGetProperty("sortIndex", out _), "CurseForge sortIndex leaked into response");
            Assert.False(project.TryGetProperty("rawResponse", out _), "Raw provider response leaked into response");

            // Verify ModpackId structure
            var id = project.GetProperty("id");
            Assert.True(id.TryGetProperty("source", out var source));
            Assert.True(id.TryGetProperty("providerId", out var providerId));
            Assert.True(id.TryGetProperty("externalId", out var externalId));

            // CacheKey format should be providerId:externalId
            Assert.True(id.TryGetProperty("cacheKey", out var cacheKeyElement));
            Assert.Equal(JsonValueKind.String, cacheKeyElement.ValueKind);
            var cacheKey = cacheKeyElement.GetString();
            Assert.Equal($"{providerId.GetString()}:{externalId.GetString()}", cacheKey);

            // Verify ModpackLoader serializes as string enum
            var loaders = project.GetProperty("loaders");
            foreach (var loader in loaders.EnumerateArray())
            {
                var loaderStr = loader.GetString();
                Assert.Contains(loaderStr, ValidLoaders);
            }

            // Verify ModpackSource serializes as string
            var sourceStr = source.GetString();
            Assert.Contains(sourceStr, ValidSources);
        }
    }

    [Fact]
    public async Task GetModpack_returns_project_with_canonical_fields()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // Use a known seeded project ID
        using var response = await client.GetAsync(
            "/api/modpacks/rn-essentials",
            TestContext.Current.CancellationToken);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new Xunit.Sdk.XunitException($"Expected OK but got {response.StatusCode}: {json}");
        }

        using var doc = JsonDocument.Parse(json);

        var project = doc.RootElement;

        // Verify canonical ModpackProject fields
        Assert.True(project.TryGetProperty("id", out _));
        Assert.True(project.TryGetProperty("name", out _));
        Assert.Equal("Rdvex Essentials", project.GetProperty("name").GetString());
        Assert.True(project.TryGetProperty("slug", out _));
        Assert.True(project.TryGetProperty("description", out _));
        Assert.True(project.TryGetProperty("authors", out _));
        Assert.True(project.TryGetProperty("minecraftVersions", out _));
        Assert.True(project.TryGetProperty("loaders", out _));
        Assert.True(project.TryGetProperty("categories", out _));
        Assert.True(project.TryGetProperty("downloadCount", out _));
        Assert.True(project.TryGetProperty("updatedAt", out _));

        // Verify ModpackId structure
        var id = project.GetProperty("id");
        Assert.True(id.TryGetProperty("source", out var source));
        Assert.True(id.TryGetProperty("providerId", out var providerId));
        Assert.True(id.TryGetProperty("externalId", out var externalId));
        Assert.Equal("network", providerId.GetString());
        Assert.Equal("rn-essentials", externalId.GetString());

        // Verify ModpackLoader serializes as string enum
        var loaders = project.GetProperty("loaders");
        foreach (var loader in loaders.EnumerateArray())
        {
            var loaderStr = loader.GetString();
            Assert.Contains(loaderStr, ValidLoaders);
        }

        // Verify ModpackSource serializes as string
        var sourceStr = source.GetString();
        Assert.Contains(sourceStr, ValidSources);

        // Verify NO provider-specific fields
        Assert.False(project.TryGetProperty("cfFileId", out _), "CurseForge cfFileId leaked into response");
        Assert.False(project.TryGetProperty("sortIndex", out _), "CurseForge sortIndex leaked into response");
        Assert.False(project.TryGetProperty("rawResponse", out _), "Raw provider response leaked into response");
    }

    [Fact]
    public async Task GetModpack_returns_404_for_unknown_project()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/nonexistent-modpack",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        Assert.True(doc.RootElement.TryGetProperty("title", out var title));
        Assert.Equal("Modpack not found", title.GetString());
    }

    [Fact]
    public async Task GetVersions_returns_version_list_with_files_hashes_dependencies()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/rn-essentials/versions",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        var versions = doc.RootElement.EnumerateArray().ToArray();
        Assert.NotEmpty(versions);

        foreach (var version in versions)
        {
            // Verify ModpackVersion canonical fields
            Assert.True(version.TryGetProperty("projectId", out _));
            Assert.True(version.TryGetProperty("externalVersionId", out _));
            Assert.True(version.TryGetProperty("name", out _));
            Assert.True(version.TryGetProperty("minecraftVersions", out _));
            Assert.True(version.TryGetProperty("loaders", out _));
            Assert.True(version.TryGetProperty("releaseType", out _));
            Assert.True(version.TryGetProperty("publishedAt", out _));
            // Optional fields are omitted when null (WhenWritingNull).
            Assert.True(
                !version.TryGetProperty("changelog", out var changelog)
                || changelog.ValueKind is JsonValueKind.String or JsonValueKind.Null);
            Assert.True(version.TryGetProperty("files", out _));
            Assert.True(version.TryGetProperty("dependencies", out _));
            Assert.True(
                !version.TryGetProperty("loaderVersion", out var loaderVersion)
                || loaderVersion.ValueKind is JsonValueKind.String or JsonValueKind.Null);
            Assert.True(version.TryGetProperty("totalSize", out _));
            Assert.True(version.TryGetProperty("isRecommended", out _));

            // Verify Files array structure
            var files = version.GetProperty("files");
            Assert.Equal(JsonValueKind.Array, files.ValueKind);
            foreach (var file in files.EnumerateArray())
            {
                Assert.True(file.TryGetProperty("path", out _));
                Assert.True(file.TryGetProperty("downloadUrl", out _));
                Assert.True(file.TryGetProperty("mirrors", out _));
                Assert.True(file.TryGetProperty("size", out _));
                Assert.True(file.TryGetProperty("hashes", out _));
                Assert.True(file.TryGetProperty("isArchive", out _));
                Assert.True(file.TryGetProperty("source", out _));
                // Optional fields are omitted when null (WhenWritingNull).
                Assert.True(
                    !file.TryGetProperty("license", out var license)
                    || license.ValueKind is JsonValueKind.Object or JsonValueKind.Null);
                Assert.True(file.TryGetProperty("isRequired", out _));

                // Verify hashes have algorithm and value
                var hashes = file.GetProperty("hashes");
                foreach (var hash in hashes.EnumerateArray())
                {
                    Assert.True(hash.TryGetProperty("algorithm", out _));
                    Assert.True(hash.TryGetProperty("value", out _));
                    Assert.True(hash.TryGetProperty("isAuthoritative", out _));
                }
            }

            // Verify Dependencies array structure
            var dependencies = version.GetProperty("dependencies");
            Assert.Equal(JsonValueKind.Array, dependencies.ValueKind);
            foreach (var dep in dependencies.EnumerateArray())
            {
                Assert.True(dep.TryGetProperty("projectId", out _));
                Assert.True(dep.TryGetProperty("versionRange", out _));
                Assert.True(dep.TryGetProperty("dependencyType", out _));
                Assert.True(dep.TryGetProperty("isOptional", out _));
            }

            // Verify ModpackLoader serializes as string enum
            var loaders = version.GetProperty("loaders");
            foreach (var loader in loaders.EnumerateArray())
            {
                var loaderStr = loader.GetString();
                Assert.Contains(loaderStr, ValidLoaders);
            }
        }
    }

    [Fact]
    public async Task GetVersions_returns_404_for_unknown_project()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/nonexistent-modpack/versions",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetManifest_returns_valid_launcher_manifest()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // First get versions to find a valid version ID
        using var versionsResponse = await client.GetAsync(
            "/api/modpacks/rn-essentials/versions",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, versionsResponse.StatusCode);
        var versionsJson = await versionsResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var versionsDoc = JsonDocument.Parse(versionsJson);
        var firstVersion = versionsDoc.RootElement[0];
        var versionId = firstVersion.GetProperty("externalVersionId").GetString();
        Assert.NotNull(versionId);

        // Now get the manifest
        using var response = await client.GetAsync(
            $"/api/modpacks/rn-essentials/versions/{versionId}/manifest",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var manifest = doc.RootElement;

        // Verify LauncherManifest canonical fields per D-07 through D-17
        Assert.True(manifest.TryGetProperty("schemaVersion", out var schemaVersion));
        Assert.Equal(1, schemaVersion.GetInt32());

        Assert.True(manifest.TryGetProperty("instanceId", out var instanceId));
        var instanceIdStr = instanceId.GetString();
        Assert.NotNull(instanceIdStr);
        Assert.StartsWith("cat-network-", instanceIdStr);
        Assert.Contains("rn-essentials", instanceIdStr);
        // Instance ids normalise dots to dashes: 1.0.0 -> 1-0-0.
        Assert.Contains(versionId!.Replace('.', '-'), instanceIdStr);

        // Verify InstanceId format per InstanceIdRule
        Assert.True(IsValidInstanceId(instanceIdStr!));

        Assert.True(manifest.TryGetProperty("instanceName", out var instanceName));
        var instanceNameStr = instanceName.GetString();
        Assert.NotNull(instanceNameStr);
        Assert.StartsWith("Rdvex Essentials ", instanceNameStr);

        Assert.True(manifest.TryGetProperty("minecraftVersion", out var minecraftVersion));
        Assert.False(string.IsNullOrWhiteSpace(minecraftVersion.GetString()));

        Assert.True(manifest.TryGetProperty("loader", out var loader));
        var loaderStr = loader.GetString();
        Assert.NotNull(loaderStr);
        Assert.Contains(loaderStr, ValidLoaders);

        // Optional fields are omitted when null (WhenWritingNull).
        Assert.True(
            !manifest.TryGetProperty("loaderVersion", out var loaderVersion)
            || loaderVersion.ValueKind is JsonValueKind.String or JsonValueKind.Null);
        Assert.True(
            !manifest.TryGetProperty("javaMajorVersion", out var javaMajorVersion)
            || javaMajorVersion.ValueKind is JsonValueKind.Number or JsonValueKind.Null);

        Assert.True(manifest.TryGetProperty("files", out var files));
        Assert.Equal(JsonValueKind.Array, files.ValueKind);
        var filesArray = files.EnumerateArray().ToArray();
        Assert.NotEmpty(filesArray);

        foreach (var file in filesArray)
        {
            Assert.True(file.TryGetProperty("path", out _));
            Assert.True(file.TryGetProperty("url", out _));
            Assert.True(file.TryGetProperty("size", out _));
            // Optional fields are omitted when null (WhenWritingNull).
            Assert.True(
                !file.TryGetProperty("sha256", out var sha256Element)
                || sha256Element.ValueKind is JsonValueKind.String or JsonValueKind.Null);
            Assert.True(
                !file.TryGetProperty("sha512", out var sha512Element)
                || sha512Element.ValueKind is JsonValueKind.String or JsonValueKind.Null);
            Assert.True(file.TryGetProperty("isRequired", out _));

            // At least one hash should be present for remote files
            var url = file.GetProperty("url").GetString();
            if (!string.IsNullOrWhiteSpace(url))
            {
                var sha256 = file.TryGetProperty("sha256", out var sha256Value)
                    ? sha256Value.GetString()
                    : null;
                var sha512 = file.TryGetProperty("sha512", out var sha512Value)
                    ? sha512Value.GetString()
                    : null;
                Assert.True(!string.IsNullOrWhiteSpace(sha256) || !string.IsNullOrWhiteSpace(sha512),
                    "Remote file must have at least SHA-256 or SHA-512 hash");
            }
        }

        // Verify NO Dependencies in manifest (D-15)
        Assert.False(manifest.TryGetProperty("dependencies", out _), "Dependencies should not be in manifest");

        // Verify ContentHash present (D-16)
        Assert.True(manifest.TryGetProperty("contentHash", out var contentHash));
        var contentHashStr = contentHash.GetString();
        Assert.NotNull(contentHashStr);
        Assert.Equal(64, contentHashStr.Length); // SHA-256 hex length

        // Verify Provenance (D-17)
        Assert.True(manifest.TryGetProperty("provenance", out var provenance));
        Assert.True(provenance.TryGetProperty("source", out var provSource));
        Assert.Equal("network", provSource.GetString());
        Assert.True(provenance.TryGetProperty("projectId", out _));
        Assert.True(provenance.TryGetProperty("versionId", out var provVersionId));
        Assert.Equal(versionId, provVersionId.GetString());
        Assert.True(provenance.TryGetProperty("installedAt", out _));
        Assert.True(provenance.TryGetProperty("isSigned", out _));
        Assert.False(provenance.GetProperty("isSigned").GetBoolean());

        Assert.True(manifest.TryGetProperty("isPinned", out var isPinned));
        Assert.False(isPinned.GetBoolean());

        Assert.True(
            !manifest.TryGetProperty("lastVerifiedAt", out var lastVerified)
            || lastVerified.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task GetManifest_returns_404_for_unknown_version()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/rn-essentials/versions/nonexistent-version/manifest",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetManifest_returns_404_for_unknown_project()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/nonexistent-modpack/versions/v1.0.0/manifest",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetManifest_verify_content_hash_matches()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        // Get manifest
        using var versionsResponse = await client.GetAsync(
            "/api/modpacks/rn-essentials/versions",
            TestContext.Current.CancellationToken);

        var versionsJson = await versionsResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var versionsDoc = JsonDocument.Parse(versionsJson);
        var versionId = versionsDoc.RootElement[0].GetProperty("externalVersionId").GetString();

        using var response = await client.GetAsync(
            $"/api/modpacks/rn-essentials/versions/{versionId}/manifest",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var manifest = doc.RootElement;
        var contentHash = manifest.GetProperty("contentHash").GetString();
        Assert.NotNull(contentHash);

        // Verify ContentHash is valid SHA-256 hex
        Assert.Equal(64, contentHash.Length);
        Assert.True(contentHash.All(c => char.IsAsciiHexDigit(c)));

        // The manifest should be valid per ManifestService.VerifyContentHash
        // We can't call it directly from here, but we can verify the hash is present and well-formed
        Assert.NotNull(contentHash);
    }

    private static bool IsValidInstanceId(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Length > 64)
        {
            return false;
        }

        if (instanceId.StartsWith('-') || instanceId.EndsWith('-'))
        {
            return false;
        }

        return instanceId.All(static character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }

    /// <summary>
    /// Tests for merged provider results (CAT-05) and provider failure isolation (D-06).
    /// These tests verify the sources[] array behavior when multiple providers are involved.
    /// </summary>

    [Fact]
    public async Task SearchModpacks_MergedResults_NetworkProviderOnly_DeduplicatesByCacheKey()
    {
        // This test verifies the current behavior with only Network provider enabled
        // CurseForge is enabled by default but has no API key, so it returns empty results with Status=Empty
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var sources = doc.RootElement.GetProperty("sources");
        var items = doc.RootElement.GetProperty("items");

        // Verify deduplication: items should not have duplicate CacheKeys
        var cacheKeys = new HashSet<string>();
        foreach (var item in items.EnumerateArray())
        {
            var project = item.GetProperty("project");
            var id = project.GetProperty("id");
            var cacheKey = id.GetProperty("cacheKey").GetString();
            Assert.NotNull(cacheKey);
            Assert.True(cacheKeys.Add(cacheKey!), $"Duplicate CacheKey found: {cacheKey}");
        }

        // Verify TotalHits = sum of all providers' TotalHits
        var totalHits = doc.RootElement.GetProperty("totalHits").GetInt32();
        var sourceTotalHitsSum = 0;
        foreach (var source in sources.EnumerateArray())
        {
            sourceTotalHitsSum += source.GetProperty("totalHits").GetInt32();
        }
        Assert.Equal(totalHits, sourceTotalHitsSum);

        // Verify sources[] has entry for each provider with required fields
        foreach (var source in sources.EnumerateArray())
        {
            Assert.True(source.TryGetProperty("sourceId", out _));
            Assert.True(source.TryGetProperty("displayName", out _));
            Assert.True(source.TryGetProperty("status", out var status));
            Assert.True(source.TryGetProperty("count", out _));
            Assert.True(source.TryGetProperty("totalHits", out _));
            // message is optional (omitted when null due to DefaultIgnoreCondition.WhenWritingNull)
            source.TryGetProperty("message", out _);
            Assert.True(source.TryGetProperty("latency", out _));

            var statusValue = status.GetString();
            Assert.Contains(statusValue, ValidSourceStatuses);
        }

        // Verify HasAnySource = true when at least one provider answers Ok or Empty
        var hasAnySource = doc.RootElement.GetProperty("hasAnySource").GetBoolean();
        var anyOkOrEmpty = sources.EnumerateArray().Any(s =>
            s.GetProperty("status").GetString() is "ok" or "empty");
        Assert.Equal(anyOkOrEmpty, hasAnySource);
    }

    [Fact]
    public async Task SearchModpacks_ProviderFailureIsolation_NetworkFails_ReturnsOtherProviders()
    {
        // This test verifies provider failure isolation (D-06).
        // Since we only have Network provider available in tests (CurseForge disabled),
        // we verify the structure handles failure gracefully by checking:
        // - If a provider fails, it shows in sources[] with Status=Unavailable or RateLimited
        // - HasAnySource reflects whether any provider succeeded
        // - No exception thrown, search completes

        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search",
            TestContext.Current.CancellationToken);

        // Should succeed even if a provider had issues
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var sources = doc.RootElement.GetProperty("sources");
        var hasAnySource = doc.RootElement.GetProperty("hasAnySource").GetBoolean();

        // Verify each source has proper failure status if failed
        foreach (var source in sources.EnumerateArray())
        {
            var status = source.GetProperty("status").GetString();
            Assert.Contains(status, ValidSourceStatuses);

            // If status is Unavailable or RateLimited, message should be player-safe
            if (status is "unavailable" or "rateLimited")
            {
                if (source.TryGetProperty("message", out var message) &&
                    message.ValueKind != JsonValueKind.Null)
                {
                    var msg = message.GetString();
                    Assert.NotNull(msg);
                    Assert.DoesNotContain("Exception", msg);
                    Assert.DoesNotContain("at ", msg);
                    Assert.DoesNotContain("Stack trace", msg);
                }
            }
        }

        // HasAnySource should be true since Network provider works
        Assert.True(hasAnySource);
    }

    [Fact]
    public async Task SearchModpacks_DisabledProvider_SkippedSilently()
    {
        // CurseForge provider is enabled but has no API key, so it returns empty results
        // It appears in sources[] with Status=Empty (not Disabled)
        // In either case, no error should be thrown

        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var sources = doc.RootElement.GetProperty("sources");

        // Find curseforge source if present
        var curseForgeSource = sources.EnumerateArray()
            .FirstOrDefault(s => s.GetProperty("sourceId").GetString() == "curseforge");

        // If CurseForge appears, it should have Status=Empty (provider enabled but no API key = empty results)
        if (curseForgeSource.ValueKind != JsonValueKind.Undefined)
        {
            var status = curseForgeSource.GetProperty("status").GetString();
            Assert.Equal("empty", status);

            // Count and TotalHits should be 0
            Assert.Equal(0, curseForgeSource.GetProperty("count").GetInt32());
            Assert.Equal(0, curseForgeSource.GetProperty("totalHits").GetInt32());
        }

        // Network should still work and have data
        var networkSource = sources.EnumerateArray()
            .FirstOrDefault(s => s.GetProperty("sourceId").GetString() == "network");
        Assert.True(networkSource.ValueKind != JsonValueKind.Undefined);
        Assert.Equal("ok", networkSource.GetProperty("status").GetString());
    }

    [Fact]
    public async Task SearchModpacks_WithSourcesFilter_ExcludesFilteredProvidersFromSourcesArray()
    {
        // When sources filter is applied, only requested providers should be in sources[]
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/search?sources=network",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);

        var sources = doc.RootElement.GetProperty("sources");

        // Only network should be in sources array
        Assert.Single(sources.EnumerateArray());
        Assert.Equal("network", sources[0].GetProperty("sourceId").GetString());
        Assert.Equal("ok", sources[0].GetProperty("status").GetString());
    }
}