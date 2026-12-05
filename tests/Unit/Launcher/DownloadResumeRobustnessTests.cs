using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Domain.Hashing;
using Rdvex.Launcher.Core.Infrastructure.Downloads;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// Robustez de download: <c>FileShare.Read</c> no append, resume validado por
/// <c>If-Range</c> (ETag/Last-Modified em sidecar) e retry com backoff.
/// </summary>
public class DownloadResumeRobustnessTests
{
    private static readonly byte[] Payload =
        Encoding.UTF8.GetBytes("Rdvex: corpo deterministico para provar resume com If-Range e retry com backoff.");

    [Fact]
    public void OpenAppend_permite_leitura_simultanea_do_arquivo()
    {
        var root = NewTempRoot();
        try
        {
            var path = Path.Combine(root, "append.bin");
            var fileSystem = new SystemFileSystem();

            using var append = fileSystem.OpenAppend(path);
            append.Write(Payload, 0, Payload.Length);
            append.Flush();

            // FileShare.Read no writer: um leitor concorrente precisa abrir.
            using var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            read.CopyTo(memory);

            Assert.Equal(Payload, memory.ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Resume_com_etag_valido_envia_if_range_e_continua_do_offset()
    {
        var split = Payload.Length / 3;
        var root = NewTempRoot();
        try
        {
            var destination = Path.Combine(root, "payload.bin");
            var partial = destination + ".partial";
            await File.WriteAllBytesAsync(
                partial,
                Payload.AsMemory(0, split).ToArray(),
                TestContext.Current.CancellationToken);
            await WriteMetadataAsync(partial, "\"v1\"", lastModified: null);

            using var handler = new ValidatorHandler(Payload, currentEtag: "\"v1\"");
            var manager = NewManager(handler, root);

            var result = await manager.DownloadAsync(
                Batch(destination),
                progress: null,
                TestContext.Current.CancellationToken);

            var item = Assert.Single(result.Items);
            Assert.True(item.Outcome == DownloadOutcome.Completed, item.ErrorMessage);
            Assert.True(handler.ServedPartial, "o servidor deveria ter aceitado o If-Range e respondido 206");
            Assert.Equal("\"v1\"", handler.IfRange);
            Assert.Equal(split, handler.RangeFrom);
            Assert.Equal(Payload, File.ReadAllBytes(destination));
            Assert.False(File.Exists(partial), "o parcial deve ter sido promovido ao destino");
            Assert.False(File.Exists(partial + ".meta"), "o sidecar deve morrer junto com o parcial");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Resume_com_etag_invalido_recebe_200_e_recomeca_do_zero()
    {
        var split = Payload.Length / 3;
        var root = NewTempRoot();
        try
        {
            var destination = Path.Combine(root, "payload.bin");
            var partial = destination + ".partial";
            await File.WriteAllBytesAsync(
                partial,
                Payload.AsMemory(0, split).ToArray(),
                TestContext.Current.CancellationToken);
            await WriteMetadataAsync(partial, "\"v1\"", lastModified: null);

            // O recurso mudou: o ETag atual nao bate com o do parcial.
            using var handler = new ValidatorHandler(Payload, currentEtag: "\"v2\"");
            var manager = NewManager(handler, root);

            var result = await manager.DownloadAsync(
                Batch(destination),
                progress: null,
                TestContext.Current.CancellationToken);

            var item = Assert.Single(result.Items);
            Assert.True(item.Outcome == DownloadOutcome.Completed, item.ErrorMessage);
            Assert.Equal("\"v1\"", handler.IfRange);
            Assert.Equal(split, handler.RangeFrom);
            Assert.False(handler.ServedPartial, "o If-Range nao bateu; o servidor deve responder 200 com o corpo inteiro");
            Assert.Equal(Payload, File.ReadAllBytes(destination));
            Assert.False(File.Exists(partial + ".meta"), "o sidecar do parcial antigo deve ser descartado");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Resume_com_last_modified_valido_envia_if_range_com_data()
    {
        var split = Payload.Length / 2;
        var current = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var root = NewTempRoot();
        try
        {
            var destination = Path.Combine(root, "payload.bin");
            var partial = destination + ".partial";
            await File.WriteAllBytesAsync(
                partial,
                Payload.AsMemory(0, split).ToArray(),
                TestContext.Current.CancellationToken);
            await WriteMetadataAsync(partial, etag: null, lastModified: current.ToString("O", CultureInfo.InvariantCulture));

            using var handler = new LastModifiedHandler(Payload, current);
            var manager = NewManager(handler, root);

            var result = await manager.DownloadAsync(
                Batch(destination),
                progress: null,
                TestContext.Current.CancellationToken);

            var item = Assert.Single(result.Items);
            Assert.True(item.Outcome == DownloadOutcome.Completed, item.ErrorMessage);
            Assert.True(handler.ServedPartial, "o servidor deveria ter aceitado o If-Range por data");
            Assert.Equal(current, handler.IfRange);
            Assert.Equal(split, handler.RangeFrom);
            Assert.Equal(Payload, File.ReadAllBytes(destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Retry_falha_duas_vezes_e_sucede_na_terceira_com_tres_tentativas()
    {
        var root = NewTempRoot();
        try
        {
            var destination = Path.Combine(root, "retry.bin");
            using var handler = new FlakyHandler(Payload, failures: 2);
            var manager = NewManager(handler, root);

            var result = await manager.DownloadAsync(
                Batch(destination),
                progress: null,
                TestContext.Current.CancellationToken);

            var item = Assert.Single(result.Items);
            Assert.True(item.Outcome == DownloadOutcome.Completed, item.ErrorMessage);
            Assert.Equal(3, item.Attempts);
            Assert.Equal(3, handler.Requests);
            Assert.Equal(Payload, File.ReadAllBytes(destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WriteMetadataAsync(string partialPath, string? etag, string? lastModified)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { ETag = etag, LastModified = lastModified });
        await File.WriteAllTextAsync(partialPath + ".meta", json, TestContext.Current.CancellationToken);
    }

    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"rdvex-resume-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static DownloadBatchRequest Batch(string destination) => new()
    {
        Requests =
        [
            new DownloadRequest
            {
                Url = "https://rdvex.test/payload.bin",
                DestinationPath = destination,
                ExpectedSize = Payload.Length,
            }
        ],
        ContinueOnFailure = false,
    };

    private static HttpDownloadManager NewManager(HttpMessageHandler handler, string root)
    {
        var httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return new HttpDownloadManager(
            httpClient,
            new SystemFileSystem(),
            new NoopHashVerifier(),
            new NoopDownloadCache(root),
            new DownloadOptions
            {
                // DefaultMaxAttempts fica no default (3): o teste prova o padrao.
                BackoffBaseDelay = TimeSpan.FromMilliseconds(1),
                BackoffMaxDelay = TimeSpan.FromMilliseconds(1),
            });
    }

    /// <summary>Serve 206 apenas quando o If-Range bate com o ETag atual; senao, 200 inteiro.</summary>
    private sealed class ValidatorHandler(byte[] payload, string currentEtag) : HttpMessageHandler
    {
        public string? IfRange { get; private set; }

        public long? RangeFrom { get; private set; }

        public bool ServedPartial { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            IfRange = request.Headers.IfRange?.ToString();
            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            RangeFrom = range?.From;

            if (range?.From is { } from && IfRange == currentEtag)
            {
                ServedPartial = true;
                var body = payload.AsMemory((int)from).ToArray();
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(body),
                };
                partial.Headers.ETag = new EntityTagHeaderValue(currentEtag);
                partial.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(from, payload.Length - 1, payload.Length);
                return Task.FromResult(partial);
            }

            var full = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
            full.Headers.ETag = new EntityTagHeaderValue(currentEtag);
            return Task.FromResult(full);
        }
    }

    /// <summary>Serve 206 apenas quando o If-Range (data) bate com o Last-Modified atual.</summary>
    private sealed class LastModifiedHandler(byte[] payload, DateTimeOffset current) : HttpMessageHandler
    {
        public DateTimeOffset? IfRange { get; private set; }

        public long? RangeFrom { get; private set; }

        public bool ServedPartial { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            IfRange = request.Headers.IfRange?.Date;
            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            RangeFrom = range?.From;

            if (range?.From is { } from && IfRange == current)
            {
                ServedPartial = true;
                var body = payload.AsMemory((int)from).ToArray();
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(body),
                };
                partial.Content.Headers.LastModified = current;
                partial.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(from, payload.Length - 1, payload.Length);
                return Task.FromResult(partial);
            }

            var full = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
            full.Content.Headers.LastModified = current;
            return Task.FromResult(full);
        }
    }

    private sealed class FlakyHandler(byte[] payload, int failures) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            if (Requests <= failures)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            });
        }
    }

    private sealed class NoopHashVerifier : IHashVerifier
    {
        public Task<HashValue> ComputeAsync(Stream stream, HashAlgorithmKind algorithm, CancellationToken cancellationToken) =>
            Task.FromResult(HashValue.Sha256(Convert.ToHexString(SHA256.HashData(ReadAll(stream)))));

        public Task<bool> VerifyAsync(Stream stream, HashValue expected, CancellationToken cancellationToken) =>
            Task.FromResult(HashValue.Sha256(Convert.ToHexString(SHA256.HashData(ReadAll(stream)))).Matches(expected.Hex));

        public Task<HashValue> ComputeFileAsync(string path, HashAlgorithmKind algorithm, CancellationToken cancellationToken) =>
            Task.FromResult(HashValue.Sha256(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));

        public Task<bool> VerifyFileAsync(string path, HashValue expected, CancellationToken cancellationToken) =>
            Task.FromResult(HashValue.Sha256(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).Matches(expected.Hex));

        private static byte[] ReadAll(Stream stream)
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
    }

    private sealed class NoopDownloadCache(string root) : IDownloadCache
    {
        public string RootDirectory => root;

        public Task<string?> TryGetAsync(HashValue key, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task PutAsync(string sourceFilePath, HashValue key, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task EvictAsync(HashValue key, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
