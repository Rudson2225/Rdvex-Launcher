using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Abstractions.Api;

public sealed class HttpLauncherApi : ILauncherApi
{
    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILauncherLog _log;
    private readonly HttpLauncherApiOptions _options;

    public HttpLauncherApi(HttpClient httpClient, HttpLauncherApiOptions options, ILauncherLog log)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        _httpClient = httpClient;
        _log = log;
        _options = options;

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        _httpClient.Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds);
        if (_options.BaseUrl != null)
        {
            _httpClient.BaseAddress = _options.BaseUrl;
        }
    }

    private static async Task<string?> ReadContentAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            return await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<T?> DeserializeAsync<T>(HttpContent content, JsonSerializerOptions options, CancellationToken cancellationToken)
        where T : class
    {
        var json = await ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<T>(json, options);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<T>?> DeserializeListAsync<T>(HttpContent content, JsonSerializerOptions options, CancellationToken cancellationToken)
        where T : class
    {
        var json = await ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<IReadOnlyList<T>>(json, options);
        }
        catch
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> SendGetAsync(string requestPath, CancellationToken cancellationToken)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, requestPath);

        // D-08: exactly one retry with jitter on transient failures (5xx/timeout/429)
        // No Polly — hand-rolled, ~20 lines
        HttpResponseMessage? response = null;
        bool alreadyRetried = false;

        while (true)
        {
            try
            {
                response = await _httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);

                // First attempt only: if status is transient (5xx or 429), retry once with jitter
                if (!alreadyRetried && (response.StatusCode >= HttpStatusCode.InternalServerError ||
                                      response.StatusCode == HttpStatusCode.TooManyRequests))
                {
                    Thread.Sleep(new Random().Next(0, 1000));
                    await Task.Delay(TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(new Random().Next(0, 1000)), cancellationToken).ConfigureAwait(false);
                    alreadyRetried = true;
                    continue; // one more iteration
                }

                break; // success, non-transient failure, or already retried
            }
            catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested == false)
            {
                // Timeout — retry once with jitter (only on first attempt)
                if (!alreadyRetried)
                {
                    Thread.Sleep(new Random().Next(0, 1000));
                    await Task.Delay(TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(new Random().Next(0, 1000)), cancellationToken).ConfigureAwait(false);
                    alreadyRetried = true;
                    continue; // one more iteration
                }

                throw; // rethrow on second timeout failure
            }
        }

        return response!;
    }

    // O adapter e o unico lugar que conhece o formato de JSON da API. O Core
    // nao deve referenciar DTOs do MVC: abaixo estao apenas os contratos de
    // fio das rotas /api/modpacks/search e /api/modpacks/{id}/versions.
    private sealed class RdvexSearchResponseDto
    {
        public List<RdvexSearchItemDto>? Items { get; init; }
        public int TotalHits { get; init; }
        public int Page { get; init; }
        public int PageSize { get; init; }
    }

    private sealed class RdvexSearchItemDto
    {
        public RdvexProjectDto? Project { get; init; }
        public string? LatestVersionName { get; init; }
        public long DownloadCount { get; init; }
        public string? IconUrl { get; init; }
    }

    private sealed class RdvexProjectDto
    {
        public RdvexProjectIdDto? Id { get; init; }
        public string? Name { get; init; }
        public string? Description { get; init; }
        public string? IconUrl { get; init; }
        public string? WebsiteUrl { get; init; }
        public List<RdvexAuthorDto>? Authors { get; init; }
        public List<RdvexCategoryDto>? Categories { get; init; }
        public long DownloadCount { get; init; }
    }

    private sealed class RdvexProjectIdDto
    {
        public string? ExternalId { get; init; }
        public string? ProviderId { get; init; }
    }

    private sealed class RdvexAuthorDto
    {
        public string? Name { get; init; }
    }

    private sealed class RdvexCategoryDto
    {
        public string? Id { get; init; }
        public string? Name { get; init; }
    }

    private sealed class RdvexVersionDto
    {
        public string? ExternalVersionId { get; init; }
        public string? Name { get; init; }
        public List<string>? MinecraftVersions { get; init; }
        public List<string>? Loaders { get; init; }
        public string? ReleaseType { get; init; }
        public DateTimeOffset? PublishedAt { get; init; }
        public string? LoaderVersion { get; init; }
        public long TotalSize { get; init; }
        public List<RdvexFileDto>? Files { get; init; }
    }

    private sealed class RdvexFileDto
    {
        public long Size { get; init; }
    }

    #region ILauncherApi implementation

    public async Task<CataloguePage<ModpackSummary>> SearchModpacksAsync(ModpackSearchQuery query, CancellationToken cancellationToken)
    {
        // A API e zero-based; o Core e one-based (ModpackSearchQuery.Page = 1).
        // Os nomes dos parametros seguem o controller: query, loaders, page, pageSize.
        var zeroBasedPage = query.Page <= 1 ? 0 : query.Page - 1;
        var requestPath = $"/api/modpacks/search?query={Uri.EscapeDataString(query.Text ?? string.Empty)}&page={zeroBasedPage}&pageSize={query.PageSize}";
        if (!string.IsNullOrWhiteSpace(query.Loader))
        {
            requestPath += $"&loaders={Uri.EscapeDataString(query.Loader)}";
        }

        var response = await SendGetAsync(requestPath, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new LauncherApiException(HttpStatusCode.NotFound, "Catalogue not found");
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on SearchModpacksAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on SearchModpacksAsync");
        }

        var payload = await DeserializeAsync<RdvexSearchResponseDto>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
        if (payload?.Items is null)
        {
            throw new LauncherApiException(HttpStatusCode.BadGateway, "Empty catalogue response");
        }

        // items[].project e o objeto do contrato da API, nunca items[].id.
        var items = payload.Items
            .Where(static item => item.Project is not null)
            .Select(static item =>
            {
                var project = item.Project!;
                var id = project.Id?.ExternalId
                    ?? (project.Id?.ProviderId is { Length: > 0 } providerId
                        ? providerId + ":" + (project.Id.ExternalId ?? string.Empty)
                        : string.Empty);

                return new ModpackSummary
                {
                    Id = id,
                    Name = project.Name ?? string.Empty,
                    Summary = project.Description,
                    Author = project.Authors?.FirstOrDefault()?.Name,
                    IconUrl = item.IconUrl ?? project.IconUrl,
                    DownloadCount = item.DownloadCount != 0 ? item.DownloadCount : project.DownloadCount,
                    Categories = project.Categories is null
                        ? []
                        : project.Categories
                            .Select(static category => category.Name ?? category.Id ?? string.Empty)
                            .Where(static category => category.Length > 0)
                            .ToArray(),
                };
            })
            .ToArray();

        return new CataloguePage<ModpackSummary>
        {
            Items = items,
            Total = payload.TotalHits,
            Page = Math.Max(1, payload.Page + 1), // converte pagina zero-based da API para one-based do Core
            PageSize = payload.PageSize,
        };
    }

    public async Task<ModpackDetail?> GetModpackAsync(string modpackId, CancellationToken cancellationToken)
    {
        var response = await SendGetAsync($"/api/modpacks/{modpackId}", cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on GetModpackAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on GetModpackAsync");
        }

        return await DeserializeAsync<ModpackDetail>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ModpackVersionSummary>> GetVersionsAsync(string modpackId, CancellationToken cancellationToken)
    {
        var response = await SendGetAsync($"/api/modpacks/{modpackId}/versions", cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new LauncherApiException(HttpStatusCode.NotFound, "Modpack versions not found");
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on GetVersionsAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on GetVersionsAsync");
        }

        // Na API a chave da versao e externalVersionId, nao id; o tamanho vem
        // de totalSize (ou da soma dos files) e o estado de releaseType.
        var versions = await DeserializeListAsync<RdvexVersionDto>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
        if (versions is null)
        {
            return Array.Empty<ModpackVersionSummary>();
        }

        return versions
            .Select(static version =>
            {
                var fileSize = version.TotalSize > 0
                    ? version.TotalSize
                    : version.Files?.Sum(static file => file.Size) ?? 0;

                return new ModpackVersionSummary
                {
                    Id = version.ExternalVersionId ?? string.Empty,
                    Name = version.Name ?? string.Empty,
                    MinecraftVersion = version.MinecraftVersions?.FirstOrDefault() ?? string.Empty,
                    Loader = version.Loaders?.FirstOrDefault() ?? "vanilla",
                    LoaderVersion = version.LoaderVersion,
                    PublishedAt = version.PublishedAt,
                    IsRecommended = string.Equals(version.ReleaseType, "release", StringComparison.OrdinalIgnoreCase),
                    FileSizeBytes = fileSize,
                };
            })
            .ToArray();
    }

    public async Task<LauncherManifest> GetManifestAsync(string modpackId, string versionId, CancellationToken cancellationToken)
    {
        var response = await SendGetAsync($"/api/modpacks/{modpackId}/versions/{versionId}/manifest", cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on GetManifestAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on GetManifestAsync");
        }

        var manifest = await DeserializeAsync<LauncherManifest>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
        return manifest ?? throw new LauncherApiException(HttpStatusCode.BadGateway, "Empty manifest response");
    }

    public async Task<IReadOnlyList<NewsItem>> GetNewsAsync(CancellationToken cancellationToken)
    {
        var response = await SendGetAsync("/api/news", cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new LauncherApiException(HttpStatusCode.NotFound, "News not found");
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on GetNewsAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on GetNewsAsync");
        }

        var list = await DeserializeListAsync<NewsItem>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
        return list ?? Array.Empty<NewsItem>();
    }

    public async Task<IReadOnlyList<GameServerInfo>> GetServersAsync(CancellationToken cancellationToken)
    {
        var response = await SendGetAsync("/api/servers", cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new LauncherApiException(HttpStatusCode.NotFound, "Servers not found");
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on GetServersAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on GetServersAsync");
        }

        var list = await DeserializeListAsync<GameServerInfo>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
        return list ?? Array.Empty<GameServerInfo>();
    }

    public async Task<IReadOnlyList<CommunityLink>> GetCommunityLinksAsync(CancellationToken cancellationToken)
    {
        var response = await SendGetAsync("/api/community-links", cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new LauncherApiException(HttpStatusCode.NotFound, "Community links not found");
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadContentAsync(response.Content, cancellationToken).ConfigureAwait(false);
            _log.Error("api", $"HTTP {(int)response.StatusCode} on GetCommunityLinksAsync: {problem}");
            throw new LauncherApiException(response.StatusCode, "HTTP error on GetCommunityLinksAsync");
        }

        var list = await DeserializeListAsync<CommunityLink>(response.Content, _jsonOptions, cancellationToken).ConfigureAwait(false);
        return list ?? Array.Empty<CommunityLink>();
    }

    #endregion
}