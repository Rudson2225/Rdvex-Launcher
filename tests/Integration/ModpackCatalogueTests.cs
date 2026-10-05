using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace RedeNerd.IntegrationTests;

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

        // Search for "essentials" should match "Rede Nerd Essentials"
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
        Assert.Equal("Rede Nerd Essentials", items[0].GetProperty("project").GetProperty("name").GetString());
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

        // First should be "Rede Nerd All In One" (1280 downloads) then "Essentials" (640)
        var firstName = items[0].GetProperty("project").GetProperty("name").GetString();
        var secondName = items[1].GetProperty("project").GetProperty("name").GetString();
        Assert.Equal("Rede Nerd All In One", firstName);
        Assert.Equal("Rede Nerd Essentials", secondName);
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
}