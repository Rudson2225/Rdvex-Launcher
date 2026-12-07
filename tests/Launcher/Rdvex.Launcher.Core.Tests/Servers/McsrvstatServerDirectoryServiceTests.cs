using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions.Servers;
using Rdvex.Launcher.Core.Infrastructure.Servers;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Servers;

/// <summary>
/// O status de servidores precisa tolerar falha individual, repetir um
/// online:false transitorio e medir ping no IP/porta resolvidos — nao no tempo
/// da chamada HTTP.
/// </summary>
public sealed class McsrvstatServerDirectoryServiceTests
{
    private static readonly CuratedServer Alpha = new() { Name = "Alpha", Host = "alpha.example" };
    private static readonly CuratedServer Beta = new() { Name = "Beta", Host = "beta.example" };

    private const string OnlineJson = """
        {
          "online": true,
          "ip": "203.0.113.10",
          "port": 25566,
          "players": { "online": 42, "max": 100 },
          "version": "1.21.4",
          "protocol": { "name": "1.21.4" },
          "motd": { "clean": ["Line one", "Line two"] },
          "icon": "data:image/png;base64,AAAA",
          "debug": { "ping": true }
        }
        """;

    [Fact]
    public async Task Consulta_online_preenche_campos_e_mede_ping_no_ip_resolvido()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(33);
        using var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha]);

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        servers.Should().ContainSingle();
        var server = servers[0];
        server.Name.Should().Be("Alpha");
        server.Address.Should().Be("alpha.example");
        server.Port.Should().Be(25566);
        server.PlayersOnline.Should().Be(42);
        server.PlayersMax.Should().Be(100);
        server.Version.Should().Be("1.21.4");
        server.Motd.Should().Be("Line one\nLine two");
        server.IsOnline.Should().BeTrue();
        server.PingMs.Should().Be(33);
        server.IconDataUri.Should().Be("data:image/png;base64,AAAA");

        handler.RequestUris.Should().ContainSingle()
            .Which.Should().Be("https://api.mcsrvstat.us/3/alpha.example");
        handler.UserAgents.Should().ContainSingle()
            .Which.Should().NotBeNullOrWhiteSpace();
        pinger.Targets.Should().ContainSingle()
            .Which.Should().Be(("203.0.113.10", 25566));
    }

    [Fact]
    public async Task Servidor_offline_e_reconsultado_uma_vez()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(10);
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok("""{"online":false}"""));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha]);

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        handler.RequestCount.Should().Be(2);
        servers[0].IsOnline.Should().BeFalse();
        servers[0].PingMs.Should().BeNull();
        pinger.Targets.Should().BeEmpty();
    }

    [Fact]
    public async Task Retry_recupera_servidor_que_volta_online()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(12);
        var attempts = 0;
        using var handler = new StubHttpMessageHandler(_ => ++attempts == 1
            ? StubHttpMessageHandler.Ok("""{"online":false}""")
            : StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha]);

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        handler.RequestCount.Should().Be(2);
        servers[0].IsOnline.Should().BeTrue();
        servers[0].PingMs.Should().Be(12);
    }

    [Fact]
    public async Task Campos_ausentes_nao_quebram_o_status()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(5);
        using var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Ok("""{"online":true}"""));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha]);

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        var server = servers[0];
        server.IsOnline.Should().BeTrue();
        server.PlayersOnline.Should().BeNull();
        server.PlayersMax.Should().BeNull();
        server.Version.Should().BeNull();
        server.Motd.Should().BeNull();
        server.IconDataUri.Should().BeNull();
        server.Port.Should().BeNull();
        server.PingMs.Should().Be(5);
        pinger.Targets.Should().ContainSingle()
            .Which.Should().Be(("alpha.example", 25565));
    }

    [Fact]
    public async Task Falha_individual_marca_offline_sem_derrubar_a_lista()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(20);
        using var handler = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("alpha", StringComparison.Ordinal)
                ? throw new HttpRequestException("offline")
                : StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha, Beta]);

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        servers.Should().HaveCount(2);
        servers.Single(server => server.Name == "Alpha").IsOnline.Should().BeFalse();
        servers.Single(server => server.Name == "Beta").IsOnline.Should().BeTrue();
    }

    [Fact]
    public async Task Cache_de_cinco_minutos_evita_novas_consultas()
    {
        using var workspace = new TestWorkspace();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var pinger = new RecordingTcpPinger(15);
        using var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha, Beta], clock);

        await service.GetServersAsync(forceRefresh: false, CancellationToken.None);
        handler.RequestCount.Should().Be(2);

        await service.GetServersAsync(forceRefresh: false, CancellationToken.None);
        handler.RequestCount.Should().Be(2);

        clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await service.GetServersAsync(forceRefresh: false, CancellationToken.None);
        handler.RequestCount.Should().Be(4);
    }

    [Fact]
    public async Task Force_refresh_ignora_cache_fresco()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(15);
        using var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha]);

        await service.GetServersAsync(forceRefresh: false, CancellationToken.None);
        await service.GetServersAsync(forceRefresh: true, CancellationToken.None);

        handler.RequestCount.Should().Be(2);
    }

    [Fact]
    public async Task Json_de_cache_invalido_e_ignorado()
    {
        using var workspace = new TestWorkspace();
        var pinger = new RecordingTcpPinger(15);
        using var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha]);
        File.WriteAllText(service.CachePath, "{ isto nao e json");

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        servers.Should().ContainSingle();
        handler.RequestCount.Should().Be(1);
    }

    [Fact]
    public async Task Falha_total_mantem_o_cache_anterior()
    {
        using var workspace = new TestWorkspace();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var pinger = new RecordingTcpPinger(15);
        var offline = false;
        using var handler = new StubHttpMessageHandler(_ => offline
            ? throw new HttpRequestException("offline")
            : StubHttpMessageHandler.Ok(OnlineJson));
        using var http = new HttpClient(handler);
        var service = CreateService(http, workspace, pinger, [Alpha], clock);

        await service.GetServersAsync(forceRefresh: false, CancellationToken.None);
        offline = true;
        clock.Advance(TimeSpan.FromMinutes(6));

        var servers = await service.GetServersAsync(forceRefresh: false, CancellationToken.None);

        servers.Should().ContainSingle();
        servers[0].IsOnline.Should().BeTrue("o cache anterior e melhor que uma falha total de rede");
    }

    private static McsrvstatServerDirectoryService CreateService(
        HttpClient httpClient,
        TestWorkspace workspace,
        ITcpPinger pinger,
        IReadOnlyList<CuratedServer> servers,
        TimeProvider? timeProvider = null) =>
        new(
            httpClient,
            workspace.Paths,
            pinger,
            timeProvider: timeProvider,
            servers: servers);

    private sealed class RecordingTcpPinger(int? pingMs) : ITcpPinger
    {
        public List<(string Host, int Port)> Targets { get; } = [];

        public Task<int?> MeasureAsync(string host, int port, CancellationToken cancellationToken)
        {
            Targets.Add((host, port));
            return Task.FromResult(pingMs);
        }
    }
}
