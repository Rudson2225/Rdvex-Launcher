using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Catalogue of real, published mod loader releases, answered from each
/// loader's own public metadata contract — the same live-or-fixture discipline
/// as the provider suite (R1): the call shape is the documented upstream API,
/// and tests replay it from a local loopback server.
///
/// Upstreams probed against (2026-10-01, all HTTP 200):
/// - Fabric:  GET /v2/versions/loader/{mc}        (meta.fabricmc.net)
/// - Quilt:   GET /v3/versions/loader/{mc}        (meta.quiltmc.org)
/// - Forge:   GET maven-metadata.xml under maven.minecraftforge.net
/// - NeoForge:GET maven-metadata.xml under maven.neoforged.net
/// </summary>
public sealed class ModLoaderCatalogue : IModLoaderCatalogue
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<ModLoaderCatalogue> _logger;
    private readonly ModLoaderCatalogueOptions _options;

    public ModLoaderCatalogue(
        HttpClient httpClient,
        Microsoft.Extensions.Options.IOptions<ModLoaderCatalogueOptions>? options,
        ILogger<ModLoaderCatalogue> logger)
    {
        _httpClient = httpClient;
        _options = options?.Value ?? new ModLoaderCatalogueOptions();
        _logger = logger;
    }

    public bool KnowsLoader(string loaderId) =>
        ModpackLoaders.Parse(loaderId) is ModpackLoader.Fabric or ModpackLoader.Forge
            or ModpackLoader.NeoForge or ModpackLoader.Quilt;

    public async Task<ModLoaderRelease?> GetRecommendedAsync(
        string loaderId,
        string minecraftVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loaderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);

        var loader = ModpackLoaders.Parse(loaderId);
        try
        {
            return loader switch
            {
                ModpackLoader.Fabric => await RecommendedFabricAsync(minecraftVersion, cancellationToken),
                ModpackLoader.Quilt => await RecommendedQuiltAsync(minecraftVersion, cancellationToken),
                ModpackLoader.Forge => await RecommendedMavenAsync(loader, minecraftVersion, cancellationToken),
                ModpackLoader.NeoForge => await RecommendedMavenAsync(loader, minecraftVersion, cancellationToken),
                _ => null,
            };
        }
        catch (Exception ex)
        {
            ModLoaderLog.CatalogueQueryFailed(_logger, ex, loaderId, minecraftVersion);
            return null;
        }
    }

    public async Task<ModLoaderRelease?> GetReleaseAsync(
        string loaderId,
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loaderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loaderVersion);

        if (!KnowsLoader(loaderId))
        {
            return null;
        }

        var recommended = await GetRecommendedAsync(loaderId, minecraftVersion, cancellationToken);
        if (recommended is null)
        {
            return null;
        }

        if (!string.Equals(recommended.LoaderVersion, loaderVersion, StringComparison.OrdinalIgnoreCase))
        {
            ModLoaderLog.UnknownLoaderVersion(_logger, loaderId, loaderVersion, minecraftVersion, recommended.LoaderVersion);
            return null;
        }

        return recommended;
    }

    private async Task<ModLoaderRelease?> RecommendedFabricAsync(
        string minecraftVersion,
        CancellationToken cancellationToken)
    {
        var url = $"{_options.FabricMetaUrl.TrimEnd('/')}/v2/versions/loader/{minecraftVersion}";
        var body = await GetJsonAsync<FabricProfileEntry[]>(url, cancellationToken);
        if (body is null || body.Length == 0)
        {
            ModLoaderLog.EmptyCatalogue(_logger, "fabric", minecraftVersion);
            return null;
        }

        var chosen = body.FirstOrDefault(static e => e.Loader.Stable) ?? body[0];
        var files = new List<ModpackFile>();
        var classpath = new List<string>();

        foreach (var library in chosen.LauncherMeta.Libraries.Common)
        {
            var (path, file) = MavenFile(library.Name, library.Url, library.Sha512, library.Sha256, library.Sha1, library.Size);
            files.Add(file);
            classpath.Add(path);
        }

        return new ModLoaderRelease
        {
            LoaderId = "fabric",
            MinecraftVersion = minecraftVersion,
            LoaderVersion = chosen.Loader.Version,
            MinimumJavaMajor = chosen.LauncherMeta.MinimumJavaVersion,
            Files = files,
            ClasspathLibraries = classpath,
            MainClass = "net.fabricmc.devlaunchinjector.Main",
        };
    }

    private async Task<ModLoaderRelease?> RecommendedQuiltAsync(
        string minecraftVersion,
        CancellationToken cancellationToken)
    {
        var url = $"{_options.QuiltMetaUrl.TrimEnd('/')}/v3/versions/loader/{minecraftVersion}";
        var body = await GetJsonAsync<QuiltProfileEntry[]>(url, cancellationToken);
        if (body is null || body.Length == 0)
        {
            ModLoaderLog.EmptyCatalogue(_logger, "quilt", minecraftVersion);
            return null;
        }

        var chosen = body[0];
        var files = new List<ModpackFile>();
        var classpath = new List<string>();

        foreach (var library in chosen.LauncherMeta.Libraries.Common)
        {
            var sha512 = library.Hashes?.Sha512;
            var sha256 = library.Hashes?.Sha256;
            var sha1 = library.Hashes?.Sha1;

            var (path, file) = MavenFile(
                library.Name,
                _options.MavenCentralUrl,
                sha512,
                sha256,
                sha1,
                library.Size ?? 0);
            files.Add(file);
            classpath.Add(path);
        }

        return new ModLoaderRelease
        {
            LoaderId = "quilt",
            MinecraftVersion = minecraftVersion,
            LoaderVersion = chosen.Loader.Version,
            MinimumJavaMajor = chosen.LauncherMeta.MinimumJavaVersion,
            Files = files,
            ClasspathLibraries = classpath,
            MainClass = "org.quiltmc.loader.impl.launch.knot.KnotClient",
        };
    }

    private async Task<ModLoaderRelease?> RecommendedMavenAsync(
        ModpackLoader loader,
        string minecraftVersion,
        CancellationToken cancellationToken)
    {
        var root = loader == ModpackLoader.Forge ? _options.ForgeMavenUrl : _options.NeoForgeMavenUrl;
        var groupPath = loader == ModpackLoader.Forge ? "net/minecraftforge/forge" : "net/neoforged/neoforge";
        var url = $"{root.TrimEnd('/')}/{groupPath}/maven-metadata.xml";

        var xml = await GetStringAsync(url, cancellationToken);
        if (xml is null)
        {
            return null;
        }

        string? newest = null;
        foreach (var version in MavenMetadataVersions(xml))
        {
            var dash = version.IndexOf('-');
            if (dash <= 0)
            {
                continue;
            }

            var mc = version[..dash];
            if (!string.Equals(mc, minecraftVersion, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (newest is null || VersionComparer.Compare(version, newest) > 0)
            {
                newest = version;
            }
        }

        if (newest is null)
        {
            ModLoaderLog.NoReleaseForMinecraft(_logger, loader.ToDisplayName(), minecraftVersion);
            return null;
        }

        return new ModLoaderRelease
        {
            LoaderId = loader.ToApiString(),
            MinecraftVersion = minecraftVersion,
            LoaderVersion = newest[(minecraftVersion.Length + 1)..],
            MinimumJavaMajor = JavaForMinecraft(minecraftVersion),
            // Forge/NeoForge install through their fat installer, fetched from the same maven root.
            Files = [],
            ClasspathLibraries = [],
            MainClass = MainClassFor(loader),
        };
    }

    public static string MainClassFor(ModpackLoader loader) => loader switch
    {
        ModpackLoader.Forge => "cpw.mods.bootstraplauncher.BootstrapLauncher",
        ModpackLoader.NeoForge => "cpw.mods.bootstraplauncher.BootstrapLauncher",
        ModpackLoader.Fabric => "net.fabricmc.devlaunchinjector.Main",
        ModpackLoader.Quilt => "org.quiltmc.loader.impl.launch.knot.KnotClient",
        _ => "net.minecraft.client.main.Main",
    };

    private static int JavaForMinecraft(string minecraftVersion)
    {
        if (minecraftVersion.StartsWith("1.21", StringComparison.Ordinal))
        {
            return 21;
        }

        if (minecraftVersion.StartsWith("1.20", StringComparison.Ordinal)
            || minecraftVersion.StartsWith("1.19", StringComparison.Ordinal)
            || minecraftVersion.StartsWith("1.18", StringComparison.Ordinal))
        {
            return 17;
        }

        if (minecraftVersion.StartsWith("1.17", StringComparison.Ordinal))
        {
            return 16;
        }

        return 8;
    }

    /// <summary>Turns a maven coordinate into a manifest path and a download file.</summary>
    public static (string ManifestPath, ModpackFile File) MavenFile(
        string coordinate,
        string repositoryUrl,
        string? sha512,
        string? sha256,
        string? sha1,
        long size)
    {
        var parts = coordinate.Split(':');
        if (parts.Length != 3)
        {
            throw new FormatException($"Coordenada maven inválida: '{coordinate}'.");
        }

        var groupPath = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var relativePath = $"{groupPath}/{artifact}/{version}/{artifact}-{version}.jar";

        var hashes = new List<FileHash>();
        if (FileHash.TryCreate(HashAlgorithmKind.Sha512, sha512, isAuthoritative: true, out var h512) && h512 is not null)
        {
            hashes.Add(h512);
        }

        if (FileHash.TryCreate(HashAlgorithmKind.Sha256, sha256, isAuthoritative: true, out var h256) && h256 is not null)
        {
            hashes.Add(h256);
        }

        if (FileHash.TryCreate(HashAlgorithmKind.Sha1, sha1, isAuthoritative: true, out var h1) && h1 is not null)
        {
            hashes.Add(h1);
        }

        var file = new ModpackFile
        {
            Path = $"libraries/{relativePath}",
            DownloadUrl = $"{repositoryUrl.TrimEnd('/')}/{relativePath}",
            Size = size,
            Hashes = hashes,
        };

        return ($"libraries/{relativePath}", file);
    }

    private static List<string> MavenMetadataVersions(string xml)
    {
        var versions = new List<string>();
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var ns = doc.Root?.GetDefaultNamespace() ?? System.Xml.Linq.XNamespace.None;
            foreach (var version in doc.Descendants(ns + "version"))
            {
                var value = version.Value.Trim();
                if (!string.IsNullOrEmpty(value))
                {
                    versions.Add(value);
                }
            }
        }
        catch (Exception)
        {
            // Um XML ilegível é "sem catalogue", não uma exceção: o diagnóstico acima já diz isso.
        }

        return versions;
    }

    private async Task<T?> GetJsonAsync<T>(string url, CancellationToken cancellationToken)
        where T : class
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            ModLoaderLog.CatalogueAnswered(_logger, url, (int)response.StatusCode);
            return null;
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(
                JsonOptions.Default,
                cancellationToken);
        }
        catch (Exception ex)
        {
            ModLoaderLog.CatalogueUnreadable(_logger, ex, url);
            return null;
        }
    }

    private async Task<string?> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            ModLoaderLog.CatalogueAnswered(_logger, url, (int)response.StatusCode);
            return null;
        }

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    // --- Fabric/Quilt JSON shapes (documented upstreams, stable fields) ---

    private sealed class FabricProfileEntry
    {
        [JsonPropertyName("loader")]
        public required FabricLoaderBlock Loader { get; set; }

        [JsonPropertyName("launcherMeta")]
        public required FabricLauncherMeta LauncherMeta { get; set; }
    }

    private sealed class FabricLoaderBlock
    {
        [JsonPropertyName("version")]
        public required string Version { get; set; }

        [JsonPropertyName("stable")]
        public bool Stable { get; set; }
    }

    private sealed class FabricLauncherMeta
    {
        [JsonPropertyName("min_java_version")]
        public int MinimumJavaVersion { get; set; }

        [JsonPropertyName("libraries")]
        public required FabricLibraries Libraries { get; set; }
    }

    private sealed class FabricLibraries
    {
        [JsonPropertyName("common")]
        public List<FabricLibrary> Common { get; set; } = [];
    }

    private sealed class FabricLibrary
    {
        [JsonPropertyName("name")]
        public required string Name { get; set; }

        [JsonPropertyName("url")]
        public required string Url { get; set; }

        [JsonPropertyName("sha512")]
        public string? Sha512 { get; set; }

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; set; }

        [JsonPropertyName("sha1")]
        public string? Sha1 { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }

    private sealed class QuiltProfileEntry
    {
        [JsonPropertyName("loader")]
        public required QuiltLoaderBlock Loader { get; set; }

        [JsonPropertyName("launcherMeta")]
        public required QuiltLauncherMeta LauncherMeta { get; set; }
    }

    private sealed class QuiltLoaderBlock
    {
        [JsonPropertyName("version")]
        public required string Version { get; set; }
    }

    private sealed class QuiltLauncherMeta
    {
        [JsonPropertyName("minJavaVersion")]
        public int MinimumJavaVersion { get; set; }

        [JsonPropertyName("libraries")]
        public required QuiltLibraries Libraries { get; set; }
    }

    private sealed class QuiltLibraries
    {
        [JsonPropertyName("common")]
        public List<QuiltLibrary> Common { get; set; } = [];
    }

    private sealed class QuiltLibrary
    {
        [JsonPropertyName("name")]
        public required string Name { get; set; }

        [JsonPropertyName("hashes")]
        public QuiltHashes? Hashes { get; set; }

        [JsonPropertyName("size")]
        public long? Size { get; set; }
    }

    private sealed class QuiltHashes
    {
        [JsonPropertyName("sha512")]
        public string? Sha512 { get; set; }

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; set; }

        [JsonPropertyName("sha1")]
        public string? Sha1 { get; set; }
    }

    private static class JsonOptions
    {
        public static readonly JsonSerializerOptions Default = new()
        {
            PropertyNameCaseInsensitive = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
    }
}

/// <summary>
/// Options for the loader catalogue: the metadata roots it consults.
/// Tests point these at a loopback origin; production points them upstream.
/// </summary>
public sealed class ModLoaderCatalogueOptions
{
    public static readonly string SectionName = "ModLoaderCatalogue";

    public string FabricMetaUrl { get; set; } = "https://meta.fabricmc.net";

    public string QuiltMetaUrl { get; set; } = "https://meta.quiltmc.org";

    public string ForgeMavenUrl { get; set; } = "https://maven.minecraftforge.net";

    public string NeoForgeMavenUrl { get; set; } = "https://maven.neoforged.net";

    public string MavenCentralUrl { get; set; } = "https://repo1.maven.org/maven2";
}
