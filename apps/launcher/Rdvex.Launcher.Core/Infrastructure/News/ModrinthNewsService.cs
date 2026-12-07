using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Abstractions.News;
using Rdvex.Launcher.Core.Infrastructure.Cache;
using Rdvex.Launcher.Core.Infrastructure.Http;

namespace Rdvex.Launcher.Core.Infrastructure.News;

/// <summary>
/// Noticias do Modrinth lidas do feed RSS 2.0.
///
/// <para>
/// A API <c>/v2/news</c> nao existe; a fonte real e
/// <c>https://modrinth.com/news/feed/rss.xml</c>. O feed nao responde 304, por
/// isso o cache local com TTL de 1h e obrigatorio — sem ele cada abertura do
/// launcher baixa o XML inteiro.
/// </para>
/// <para>
/// Falha de rede ou XML invalido nao propaga: devolve o cache existente (mesmo
/// vencido) ou lista vazia. Cancelamento do chamador continua propagando.
/// O cache fica em <c>&lt;RootDirectory&gt;/news.json</c>. O <see cref="HttpClient"/>
/// injetado deve descomprimir gzip/brotli; <see cref="LauncherHttpClient.Create"/>
/// ja devolve um cliente configurado.
/// </para>
/// </summary>
public sealed class ModrinthNewsService : INewsService
{
    public const string DefaultFeedUrl = "https://modrinth.com/news/feed/rss.xml";

    private const int CacheSchemaVersion = 1;
    private const int MaxItems = 20;
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly Uri FeedUri = new(DefaultFeedUrl);

    private readonly HttpClient _httpClient;
    private readonly ILauncherLog _log;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _cacheTtl;

    public ModrinthNewsService(
        HttpClient httpClient,
        IPathProvider paths,
        ILauncherLog? log = null,
        TimeProvider? timeProvider = null,
        TimeSpan? cacheTtl = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(paths);

        _httpClient = httpClient;
        _log = log ?? NullLauncherLog.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
        CachePath = Path.Combine(paths.RootDirectory, "news.json");
    }

    /// <summary>Arquivo de cache, exposto para diagnostico e testes.</summary>
    public string CachePath { get; }

    public async Task<IReadOnlyList<NewsItem>> GetNewsAsync(
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var cacheExists = JsonCacheFile.TryRead<NewsItem>(
            CachePath,
            CacheSchemaVersion,
            out var cached,
            out var fetchedAt);

        if (!forceRefresh && cacheExists && now - fetchedAt < _cacheTtl)
        {
            return cached;
        }

        try
        {
            var items = await FetchAsync(cancellationToken).ConfigureAwait(false);

            if (!JsonCacheFile.Write(CachePath, CacheSchemaVersion, items, _timeProvider.GetUtcNow()))
            {
                _log.Warning("news", "Nao foi possivel gravar o cache de noticias.");
            }

            return items;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or XmlException or OperationCanceledException)
        {
            _log.Warning("news", "Falha ao atualizar noticias: " + exception.Message);
            return cacheExists ? cached : [];
        }
    }

    private async Task<IReadOnlyList<NewsItem>> FetchAsync(CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, FeedUri);
        request.Headers.TryAddWithoutValidation("User-Agent", LauncherHttpClient.UserAgent);

        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var xml = await response.Content
            .ReadAsStringAsync(timeoutCts.Token)
            .ConfigureAwait(false);

        return Parse(xml);
    }

    /// <summary>
    /// RSS 2.0 sem dependencia de namespace: <c>content:encoded</c> e ignorado
    /// (o resumo curto vem de <c>description</c>) e CDATA e transparente para o
    /// <see cref="XDocument"/>.
    /// </summary>
    private static List<NewsItem> Parse(string xml)
    {
        var document = XDocument.Parse(xml);
        var items = new List<NewsItem>();

        foreach (var item in document
                     .Descendants()
                     .Where(static element => element.Name.LocalName == "item")
                     .Take(MaxItems))
        {
            var title = Value(item, "title")?.Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            var link = NullIfBlank(Value(item, "link"));
            var guid = NullIfBlank(Value(item, "guid"));

            items.Add(new NewsItem
            {
                Id = guid ?? link ?? title,
                Title = title,
                Summary = NullIfBlank(Value(item, "description")),
                Url = link,
                PublishedAt = ParseDate(Value(item, "pubDate")),
            });
        }

        return items;
    }

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out var parsed)
            ? parsed
            : null;

    private static string? Value(XElement parent, string name) =>
        parent.Elements()
            .FirstOrDefault(element => element.Name.LocalName == name)
            ?.Value;

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
