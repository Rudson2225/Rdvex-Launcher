using System.Globalization;
using System.Text;
using FluentAssertions;
using Rdvex.Launcher.Core.Infrastructure.News;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.News;

/// <summary>
/// O feed do Modrinth e RSS 2.0 com CDATA. O cache precisa sobreviver a JSON
/// quebrado e a rede fora do ar sem derrubar a tela de noticias.
/// </summary>
public sealed class ModrinthNewsServiceTests
{
    private const string SampleFeed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/">
          <channel>
            <item>
              <title><![CDATA[Sandboxing: A safer way to play]]></title>
              <description><![CDATA[We need your help testing.]]></description>
              <link>https://modrinth.com/news/article/sandboxing/</link>
              <guid isPermaLink="false">https://modrinth.com/news/article/sandboxing/</guid>
              <pubDate>Tue, 01 Dec 2026 12:00:00 GMT</pubDate>
              <content:encoded><![CDATA[<p>Corpo completo que nao deve ser usado.</p>]]></content:encoded>
            </item>
            <item>
              <title>Second post</title>
              <description>Resumo simples</description>
              <link>https://modrinth.com/news/article/second/</link>
              <pubDate>Wed, 02 Dec 2026 08:30:00 GMT</pubDate>
            </item>
          </channel>
        </rss>
        """;

    [Fact]
    public async Task Parser_le_itens_do_rss_com_cdata_data_e_resumo()
    {
        using var workspace = new TestWorkspace();
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths);

        var items = await service.GetNewsAsync(forceRefresh: true, CancellationToken.None);

        items.Should().HaveCount(2);

        var first = items[0];
        first.Title.Should().Be("Sandboxing: A safer way to play");
        first.Summary.Should().Be("We need your help testing.");
        first.Url.Should().Be("https://modrinth.com/news/article/sandboxing/");
        first.Id.Should().Be("https://modrinth.com/news/article/sandboxing/");
        first.PublishedAt.Should().Be(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        first.Body.Should().BeNull("content:encoded e ignorado");

        handler.RequestCount.Should().Be(1);
        handler.RequestUris.Should().ContainSingle().Which.Should().Be(ModrinthNewsService.DefaultFeedUrl);
        handler.UserAgents.Should().ContainSingle().Which.Should().Contain("RdvexLauncher");
    }

    [Fact]
    public async Task Parser_limita_a_20_itens()
    {
        using var workspace = new TestWorkspace();
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(BuildFeed(25), "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths);

        var items = await service.GetNewsAsync(forceRefresh: true, CancellationToken.None);

        items.Should().HaveCount(20);
        items[0].Title.Should().Be("Post 0");
    }

    [Fact]
    public async Task Cache_fresco_evita_nova_requisicao()
    {
        using var workspace = new TestWorkspace();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths, timeProvider: clock);

        await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);
        var second = await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);

        handler.RequestCount.Should().Be(1);
        second.Should().HaveCount(2);
        File.Exists(service.CachePath).Should().BeTrue();
        File.Exists(service.CachePath + ".tmp").Should().BeFalse("a escrita atomica move o temporario");
    }

    [Fact]
    public async Task Cache_expira_apos_uma_hora()
    {
        using var workspace = new TestWorkspace();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths, timeProvider: clock);

        await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);
        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);

        handler.RequestCount.Should().Be(2);
    }

    [Fact]
    public async Task Force_refresh_ignora_cache_fresco()
    {
        using var workspace = new TestWorkspace();
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths);

        await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);
        await service.GetNewsAsync(forceRefresh: true, CancellationToken.None);

        handler.RequestCount.Should().Be(2);
    }

    [Fact]
    public async Task Falha_de_rede_com_cache_devolve_cache_mesmo_vencido()
    {
        using var workspace = new TestWorkspace();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var offline = false;
        using var handler = new StubHttpMessageHandler(_ => offline
            ? throw new HttpRequestException("offline")
            : StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths, timeProvider: clock);

        await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);
        offline = true;
        clock.Advance(TimeSpan.FromHours(2));

        var items = await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);

        items.Should().HaveCount(2);
    }

    [Fact]
    public async Task Sem_cache_e_falha_de_rede_devolve_lista_vazia()
    {
        using var workspace = new TestWorkspace();
        using var handler = new StubHttpMessageHandler(
            _ => throw new HttpRequestException("offline"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths);

        var items = await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);

        items.Should().BeEmpty();
    }

    [Fact]
    public async Task Json_de_cache_invalido_e_ignorado()
    {
        using var workspace = new TestWorkspace();
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths);
        File.WriteAllText(service.CachePath, "{ isto nao e json");

        var items = await service.GetNewsAsync(forceRefresh: false, CancellationToken.None);

        items.Should().HaveCount(2);
        handler.RequestCount.Should().Be(1);
    }

    [Fact]
    public async Task Cancelamento_do_chamador_propaga()
    {
        using var workspace = new TestWorkspace();
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok(SampleFeed, "application/rss+xml"));
        using var http = new HttpClient(handler);
        var service = new ModrinthNewsService(http, workspace.Paths);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => service.GetNewsAsync(forceRefresh: false, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        handler.RequestCount.Should().Be(0);
    }

    private static string BuildFeed(int count)
    {
        var builder = new StringBuilder(
            """<?xml version="1.0" encoding="UTF-8"?><rss version="2.0"><channel>""");

        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<item><title>Post {i}</title>")
                .Append(CultureInfo.InvariantCulture, $"<link>https://modrinth.com/news/article/{i}/</link>")
                .Append("<pubDate>Tue, 01 Dec 2026 12:00:00 GMT</pubDate></item>");
        }

        builder.Append("</channel></rss>");
        return builder.ToString();
    }
}
