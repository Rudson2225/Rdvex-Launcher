using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Servers;
using Rdvex.Launcher.Core.Infrastructure.Cache;
using Rdvex.Launcher.Core.Infrastructure.Http;

namespace Rdvex.Launcher.Core.Infrastructure.Servers;

/// <summary>
/// Status dos servidores curados via <c>api.mcsrvstat.us/3</c>.
///
/// <para>
/// Consultas concorrentes limitadas a 4 e prazo de 5s por servidor. Falha
/// individual vira <see cref="ServerStatus.IsOnline"/> falso; a lista sempre
/// tem um item por servidor curado. <c>online:false</c> e repetido uma vez
/// porque o provedor as vezes responde offline de forma transitoria.
/// </para>
/// <para>
/// O ping e TCP cronometrado no IP/porta devolvidos pela API, nao o tempo HTTP.
/// Cache de 5min em <c>&lt;RootDirectory&gt;/servers.json</c>; se todos ficarem
/// offline de uma vez, o cache anterior e mantido em vez de sobrescrever a
/// lista com uma falha de rede. O <see cref="HttpClient"/> injetado deve
/// descomprimir gzip/brotli; <see cref="LauncherHttpClient.Create"/> ja devolve
/// um cliente configurado.
/// </para>
/// </summary>
public sealed class McsrvstatServerDirectoryService : IServerDirectoryService
{
    public const string DefaultApiBaseUrl = "https://api.mcsrvstat.us/3/";

    private const int DefaultMinecraftPort = 25565;
    private const int CacheSchemaVersion = 1;
    private const int MaxConcurrency = 4;

    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly ITcpPinger _tcpPinger;
    private readonly ILauncherLog _log;
    private readonly TimeProvider _timeProvider;
    private readonly IReadOnlyList<CuratedServer> _servers;
    private readonly TimeSpan _cacheTtl;

    public McsrvstatServerDirectoryService(
        HttpClient httpClient,
        IPathProvider paths,
        ITcpPinger? tcpPinger = null,
        ILauncherLog? log = null,
        TimeProvider? timeProvider = null,
        IReadOnlyList<CuratedServer>? servers = null,
        TimeSpan? cacheTtl = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(paths);

        _httpClient = httpClient;
        _tcpPinger = tcpPinger ?? new TcpPinger();
        _log = log ?? NullLauncherLog.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _servers = servers ?? CuratedServers.All;
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
        CachePath = Path.Combine(paths.RootDirectory, "servers.json");
    }

    /// <summary>Arquivo de cache, exposto para diagnostico e testes.</summary>
    public string CachePath { get; }

    public async Task<IReadOnlyList<ServerStatus>> GetServersAsync(
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var cacheExists = JsonCacheFile.TryRead<ServerStatus>(
            CachePath,
            CacheSchemaVersion,
            out var cached,
            out var fetchedAt);

        if (!forceRefresh && cacheExists && now - fetchedAt < _cacheTtl)
        {
            return cached;
        }

        var statuses = await FetchAllAsync(cancellationToken).ConfigureAwait(false);

        if (statuses.Length > 0 &&
            statuses.All(static status => !status.IsOnline) &&
            cacheExists)
        {
            _log.Warning("servers", "Todos os servidores ficaram offline; mantendo o cache anterior.");
            return cached;
        }

        if (!JsonCacheFile.Write(CachePath, CacheSchemaVersion, statuses, _timeProvider.GetUtcNow()))
        {
            _log.Warning("servers", "Nao foi possivel gravar o cache de servidores.");
        }

        return statuses;
    }

    private async Task<ServerStatus[]> FetchAllAsync(CancellationToken cancellationToken)
    {
        using var semaphore = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
        var tasks = new Task<ServerStatus>[_servers.Count];

        for (var i = 0; i < _servers.Count; i++)
        {
            tasks[i] = FetchOneAsync(_servers[i], semaphore, cancellationToken);
        }

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<ServerStatus> FetchOneAsync(
        CuratedServer server,
        SemaphoreSlim semaphore,
        CancellationToken cancellationToken)
    {
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await FetchOneCoreAsync(server, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private async Task<ServerStatus> FetchOneCoreAsync(
        CuratedServer server,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ServerTimeout);

        try
        {
            var response = await QueryWithRetryAsync(server, timeoutCts.Token).ConfigureAwait(false);
            if (response is null)
            {
                return Offline(server);
            }

            int? pingMs = null;
            if (response.Online)
            {
                pingMs = await TryMeasurePingAsync(
                    response.Ip ?? server.Host,
                    response.Port ?? server.Port ?? DefaultMinecraftPort,
                    timeoutCts.Token,
                    cancellationToken).ConfigureAwait(false);
            }

            return new ServerStatus
            {
                Name = server.Name,
                Address = server.Host,
                Port = server.Port ?? response.Port,
                PlayersOnline = response.Players?.Online,
                PlayersMax = response.Players?.Max,
                Version = NullIfBlank(response.Version),
                Motd = JoinMotd(response.Motd?.Clean),
                IsOnline = response.Online,
                PingMs = pingMs,
                IconDataUri = NullIfBlank(response.Icon),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _log.Warning("servers", "Tempo esgotado ao consultar " + server.Name + ".");
            return Offline(server);
        }
    }

    private async Task<McsrvstatResponse?> QueryWithRetryAsync(
        CuratedServer server,
        CancellationToken cancellationToken)
    {
        var response = await QueryAsync(server, cancellationToken).ConfigureAwait(false);
        if (response is { Online: true })
        {
            return response;
        }

        // online:false pode ser transitorio (consulta interna do provedor).
        var retry = await QueryAsync(server, cancellationToken).ConfigureAwait(false);
        return retry ?? response;
    }

    private async Task<McsrvstatResponse?> QueryAsync(
        CuratedServer server,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(server));
            request.Headers.TryAddWithoutValidation("User-Agent", LauncherHttpClient.UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _log.Warning("servers", $"HTTP {(int)response.StatusCode} ao consultar {server.Name}.");
                return null;
            }

            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            return await JsonSerializer
                .DeserializeAsync<McsrvstatResponse>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or JsonException or NotSupportedException or UriFormatException)
        {
            _log.Warning("servers", $"Falha ao consultar {server.Name}: {exception.Message}");
            return null;
        }
    }

    private async Task<int?> TryMeasurePingAsync(
        string host,
        int port,
        CancellationToken serverToken,
        CancellationToken callerToken)
    {
        try
        {
            return await _tcpPinger.MeasureAsync(host, port, serverToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException exception)
        {
            _log.Warning(
                "servers",
                $"Falha no ping TCP de {host}:{port}: {exception.Message}");
            return null;
        }
        catch (ArgumentException exception)
        {
            _log.Warning(
                "servers",
                $"Ping TCP invalido para {host}:{port}: {exception.Message}");
            return null;
        }
    }

    private static Uri BuildUri(CuratedServer server)
    {
        var host = server.Port is null or DefaultMinecraftPort
            ? server.Host
            : server.Host + ":" + server.Port.Value.ToString(CultureInfo.InvariantCulture);

        return new Uri(DefaultApiBaseUrl + host, UriKind.Absolute);
    }

    private static ServerStatus Offline(CuratedServer server) =>
        new()
        {
            Name = server.Name,
            Address = server.Host,
            Port = server.Port,
        };

    private static string? JoinMotd(string[]? lines)
    {
        if (lines is null || lines.Length == 0)
        {
            return null;
        }

        return NullIfBlank(string.Join("\n", lines));
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record McsrvstatResponse
    {
        [JsonPropertyName("online")]
        public bool Online { get; init; }

        [JsonPropertyName("players")]
        public McsrvstatPlayers? Players { get; init; }

        [JsonPropertyName("version")]
        public string? Version { get; init; }

        [JsonPropertyName("motd")]
        public McsrvstatMotd? Motd { get; init; }

        [JsonPropertyName("ip")]
        public string? Ip { get; init; }

        [JsonPropertyName("port")]
        public int? Port { get; init; }

        [JsonPropertyName("icon")]
        public string? Icon { get; init; }
    }

    private sealed record McsrvstatPlayers
    {
        [JsonPropertyName("online")]
        public int? Online { get; init; }

        [JsonPropertyName("max")]
        public int? Max { get; init; }
    }

    private sealed record McsrvstatMotd
    {
        [JsonPropertyName("clean")]
        public string[]? Clean { get; init; }
    }
}
