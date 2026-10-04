using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.DownloadEngine;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// FASE 5's gate: the download engine against a local origin that misbehaves — 500s, 429s
/// carrying <c>Retry-After</c>, bodies that stop in the middle and content that does not
/// match the digest the plan declared.
///
/// Nothing is mocked: the real <see cref="HttpDownloader"/>, the real queue, the real
/// manager and a real HTTP origin on loopback. What the engine does under those faults is
/// exactly what the player would see.
/// </summary>
public sealed class DownloadEngineTests
{
    [Fact]
    public async Task Transient_500s_are_retried_and_the_file_still_lands()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var engine = new Engine();

        var body = Encoding.UTF8.GetBytes("conteudo integro depois de dois 500");
        origin.Add("/packs/retry-500.jar", body);
        origin.FailNext("/packs/retry-500.jar", HttpStatusCode.InternalServerError, times: 2);

        var plan = PlanFor("mods/retry-500.jar", body, origin.UrlFor("/packs/retry-500.jar"));
        var ok = await engine.Manager.DownloadAsync(plan, engine.Destination, progress: null, ct);

        Assert.True(ok, "the download should succeed once the origin recovers");
        Assert.True(
            origin.RequestsFor("/packs/retry-500.jar") >= 3,
            $"expected the engine to come back after the 500s, saw {origin.RequestsFor("/packs/retry-500.jar")} request(s)");
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(engine.Destination, "mods", "retry-500.jar"), ct));

        var item = await engine.Store.GetAsync("mods/retry-500.jar", ct);
        Assert.NotNull(item);
        Assert.Equal(DownloadState.Completed, item.State);
    }

    [Fact]
    public async Task Rate_limit_is_waited_out_and_then_downloaded()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var engine = new Engine();

        var body = Encoding.UTF8.GetBytes("conteudo apos o rate limit");
        origin.Add("/packs/rate-limited.jar", body);
        origin.FailNext(
            "/packs/rate-limited.jar",
            HttpStatusCode.TooManyRequests,
            times: 1,
            retryAfter: TimeSpan.FromSeconds(1));

        var plan = PlanFor("mods/rate-limited.jar", body, origin.UrlFor("/packs/rate-limited.jar"));

        var started = Stopwatch.GetTimestamp();
        var ok = await engine.Manager.DownloadAsync(plan, engine.Destination, progress: null, ct);
        var elapsed = Stopwatch.GetElapsedTime(started);

        Assert.True(ok, "a 429 is a pause, not a verdict");
        Assert.True(origin.RequestsFor("/packs/rate-limited.jar") >= 2, "the engine should come back after the 429");
        Assert.True(
            elapsed >= TimeSpan.FromMilliseconds(900),
            $"Retry-After was not honoured: the retry came back after {elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(engine.Destination, "mods", "rate-limited.jar"), ct));
    }

    [Fact]
    public async Task Truncated_body_is_retried_and_never_reaches_the_destination()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var engine = new Engine();

        var body = Encoding.UTF8.GetBytes("um corpo que a origem nunca termina de mandar");
        origin.Add("/packs/truncated.jar", body);
        origin.TruncateNext("/packs/truncated.jar", times: 20);

        var plan = PlanFor("mods/truncated.jar", body, origin.UrlFor("/packs/truncated.jar"));
        var ok = await engine.Manager.DownloadAsync(plan, engine.Destination, progress: null, ct);

        Assert.False(ok, "a body that never completes must not be reported as a success");
        Assert.True(
            origin.RequestsFor("/packs/truncated.jar") >= 3,
            $"expected the engine to try more than once, saw {origin.RequestsFor("/packs/truncated.jar")} request(s)");

        // The destination never receives a partial file: verification happens before the move.
        Assert.False(File.Exists(Path.Combine(engine.Destination, "mods", "truncated.jar")));

        var item = await engine.Store.GetAsync("mods/truncated.jar", ct);
        Assert.NotNull(item);
        Assert.Equal(DownloadState.Failed, item.State);
    }

    [Fact]
    public async Task Truncated_first_attempt_recovers_without_losing_the_file()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var engine = new Engine();

        var body = Encoding.UTF8.GetBytes("primeiro pedido cortado, segundo inteiro");
        origin.Add("/packs/cut-once.jar", body);
        origin.TruncateNext("/packs/cut-once.jar", times: 1);

        var plan = PlanFor("mods/cut-once.jar", body, origin.UrlFor("/packs/cut-once.jar"));
        var ok = await engine.Manager.DownloadAsync(plan, engine.Destination, progress: null, ct);

        Assert.True(ok, "one cut transfer should be recoverable by a retry");
        Assert.True(origin.RequestsFor("/packs/cut-once.jar") >= 2, "the engine should come back for the rest of the body");
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(engine.Destination, "mods", "cut-once.jar"), ct));
    }

    [Fact]
    public async Task Hash_mismatch_is_rejected_and_nothing_is_placed()
    {
        var ct = TestContext.Current.CancellationToken;

        using var origin = new LocalArtifactServer();
        using var engine = new Engine();

        // The origin serves bytes that do not match the digest the plan declares.
        var served = Encoding.UTF8.GetBytes("bytes que nao batem com o digest declarado");
        var declared = Sha512Hex(Encoding.UTF8.GetBytes("bytes que o plano esperava"));

        origin.Add("/packs/wrong-bytes.jar", served);

        var plan = new DownloadPlan
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "download-gate"),
            VersionId = "1.0.0",
            Items =
            [
                new DownloadItem
                {
                    Path = "mods/wrong-bytes.jar",
                    Url = origin.UrlFor("/packs/wrong-bytes.jar"),
                    Size = served.Length,
                    Hashes = [FileHash.Create(HashAlgorithmKind.Sha512, declared, isAuthoritative: true)],
                },
            ],
        };

        var ok = await engine.Manager.DownloadAsync(plan, engine.Destination, progress: null, ct);

        Assert.False(ok, "content that fails its digest must not be reported as a success");
        Assert.False(File.Exists(Path.Combine(engine.Destination, "mods", "wrong-bytes.jar")));

        // Re-asking the same origin for the same bytes cannot produce a different answer,
        // so a digest failure is one attempt, not a retry storm.
        Assert.Equal(1, origin.RequestsFor("/packs/wrong-bytes.jar"));

        var item = await engine.Store.GetAsync("mods/wrong-bytes.jar", ct);
        Assert.NotNull(item);
        Assert.Equal(DownloadState.Failed, item.State);
    }

    private static DownloadPlan PlanFor(string path, byte[] body, string url) =>
        new()
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "download-gate"),
            VersionId = "1.0.0",
            Items =
            [
                new DownloadItem
                {
                    Path = path,
                    Url = url,
                    Size = body.Length,
                    Hashes = [FileHash.Create(HashAlgorithmKind.Sha512, Sha512Hex(body), isAuthoritative: true)],
                },
            ],
        };

    private static string Sha512Hex(byte[] content) =>
        Convert.ToHexString(SHA512.HashData(content)).ToLowerInvariant();

    /// <summary>
    /// The engine under test, wired the way production wires it — real queue, real downloader,
    /// real content-addressed cache — on a directory of its own so nothing leaks between cases.
    /// </summary>
    private sealed class Engine : IDisposable
    {
        private readonly HttpClient _httpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

        public Engine()
        {
            var root = Path.Combine(Path.GetTempPath(), "redenerd-download-gate", Guid.NewGuid().ToString("N"));
            Destination = Path.Combine(root, "destination");
            Directory.CreateDirectory(Destination);

            var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Information).AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss.fff "; }));
            _factory = factory;
            Store = new InMemoryDownloadQueue(factory.CreateLogger<InMemoryDownloadQueue>());
            var cache = new FileDownloadCache(NullLogger<FileDownloadCache>.Instance, Path.Combine(root, "cache"));

            var downloader = new HttpDownloader(
                _httpClient,
                Options.Create(new DownloaderOptions
                {
                    // The shipped values assume a network that costs seconds. The behaviour
                    // under test is the retry itself, not how long a backoff sleeps.
                    RetryBaseDelay = TimeSpan.FromMilliseconds(40),
                    MaxAttempts = 3,
                }),
                cache,
                factory.CreateLogger<HttpDownloader>());

            Manager = new DownloadManager(
                Store,
                downloader,
                Options.Create(new DownloadManagerOptions { MaxConcurrentDownloads = 2 }),
                factory.CreateLogger<DownloadManager>());

            _root = root;
        }

        private readonly string _root;
        private readonly ILoggerFactory _factory;

        public string Destination { get; }

        public InMemoryDownloadQueue Store { get; }

        public DownloadManager Manager { get; }

        public void Dispose()
        {
            Manager.Dispose();
            _httpClient.Dispose();
            _factory.Dispose();

            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory is the runner's problem, never the test's.
            }
        }
    }
}
