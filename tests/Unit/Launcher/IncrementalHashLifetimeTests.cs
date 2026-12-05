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
/// Regressao do bug B4: o <see cref="IncrementalHash"/> usado na verificacao
/// do download deve estar vivo em <c>GetHashAndReset()</c>, inclusive no
/// caminho de resume (onde o hash do parcial e semente antes da copia).
/// </summary>
public class IncrementalHashLifetimeTests
{
    private static readonly byte[] Payload =
        Encoding.UTF8.GetBytes("Rdvex: conteudo conhecido para provar o hash incremental do download.");

    [Fact]
    public async Task Download_com_hash_valido_termina_com_sucesso_e_hash_conferido()
    {
        var expectedHex = Convert.ToHexStringLower(SHA256.HashData(Payload));
        var root = NewTempRoot();
        try
        {
            var destination = Path.Combine(root, "payload.bin");
            using var handler = new PayloadHandler(Payload);
            var manager = NewManager(handler, root);

            var result = await manager.DownloadAsync(
                Batch(destination, expectedHex),
                progress: null,
                TestContext.Current.CancellationToken);

            var item = Assert.Single(result.Items);
            Assert.Equal(DownloadOutcome.Completed, item.Outcome);
            Assert.Null(item.ErrorCode);
            Assert.True(result.AllSucceeded, result.Items[0].ErrorMessage);
            Assert.Equal(Payload, File.ReadAllBytes(destination));
            Assert.Equal(expectedHex, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(destination))));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Download_com_resume_sementeia_o_hash_do_parcial_e_verifica_o_conteudo_inteiro()
    {
        var split = Payload.Length / 2;
        var expectedHex = Convert.ToHexStringLower(SHA256.HashData(Payload));
        var root = NewTempRoot();
        try
        {
            var destination = Path.Combine(root, "payload.bin");
            var partial = destination + ".partial";
            await File.WriteAllBytesAsync(partial, Payload.AsMemory(0, split).ToArray(), TestContext.Current.CancellationToken);

            using var handler = new PayloadHandler(Payload, HttpStatusCode.PartialContent);
            // OpenAppend do SystemFileSystem usa FileShare.Read; o fake abre com
            // FileShare.ReadWrite para que a leitura de semente do parcial funcione
            // com o append aberto em qualquer SO. Aqui o share e aberto para isolar
            // apenas o ciclo de vida do IncrementalHash.
            var manager = NewManager(handler, root, new SharedAppendFileSystem());

            var result = await manager.DownloadAsync(
                Batch(destination, expectedHex),
                progress: null,
                TestContext.Current.CancellationToken);

            var item = Assert.Single(result.Items);
            Assert.True(
                item.Outcome == DownloadOutcome.Completed,
                $"esperado Completed, veio {item.Outcome} ({item.ErrorCode}): {item.ErrorMessage}");
            Assert.True(result.AllSucceeded, result.Items[0].ErrorMessage);
            Assert.True(handler.ServedRange, "o servidor falso deveria ter recebido o cabecalho Range do resume");
            Assert.Equal(Payload, File.ReadAllBytes(destination));
            Assert.Equal(expectedHex, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(destination))));
            Assert.False(File.Exists(partial), "o parcial deve ter sido promovido ao destino");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"rdvex-hash-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static DownloadBatchRequest Batch(string destination, string expectedHex) => new()
    {
        Requests =
        [
            new DownloadRequest
            {
                Url = "https://rdvex.test/payload.bin",
                DestinationPath = destination,
                ExpectedSize = Payload.Length,
                ExpectedHash = HashValue.Sha256(expectedHex),
            }
        ],
        ContinueOnFailure = false,
    };

    private static HttpDownloadManager NewManager(HttpMessageHandler handler, string root, IFileSystem? fileSystem = null)
    {
        var httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return new HttpDownloadManager(
            httpClient,
            fileSystem ?? new SystemFileSystem(),
            new NoopHashVerifier(),
            new NoopDownloadCache(root),
            new DownloadOptions
            {
                BackoffBaseDelay = TimeSpan.FromMilliseconds(1),
                BackoffMaxDelay = TimeSpan.FromMilliseconds(1),
            });
    }

    private sealed class PayloadHandler(byte[] payload, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public bool ServedRange { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = payload;
            if (status == HttpStatusCode.PartialContent)
            {
                var from = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
                ServedRange = request.Headers.Range is not null;
                body = payload.AsMemory((int)from).ToArray();
            }

            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
            if (status == HttpStatusCode.PartialContent)
            {
                response.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(payload.Length - body.Length, payload.Length - 1, payload.Length);
            }

            return Task.FromResult(response);
        }
    }

    /// <summary>IFileSystem real, exceto pelo append com leitura compartilhada.</summary>
    private sealed class SharedAppendFileSystem : IFileSystem
    {
        private readonly SystemFileSystem _inner = new();

        public bool FileExists(string path) => _inner.FileExists(path);
        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);
        public void CreateDirectory(string path) => _inner.CreateDirectory(path);
        public void DeleteFile(string path) => _inner.DeleteFile(path);
        public void DeleteDirectory(string path, bool recursive) => _inner.DeleteDirectory(path, recursive);
        public void MoveFile(string source, string destination, bool overwrite) => _inner.MoveFile(source, destination, overwrite);
        public void MoveDirectory(string source, string destination) => _inner.MoveDirectory(source, destination);
        public void CopyFile(string source, string destination, bool overwrite) => _inner.CopyFile(source, destination, overwrite);
        public long GetFileLength(string path) => _inner.GetFileLength(path);

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recursive) =>
            _inner.EnumerateFiles(directory, searchPattern, recursive);

        public IReadOnlyList<string> EnumerateDirectories(string directory) => _inner.EnumerateDirectories(directory);
        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream OpenCreate(string path) => _inner.OpenCreate(path);

        public Stream OpenAppend(string path) =>
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken) =>
            _inner.ReadAllTextAsync(path, cancellationToken);

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken) =>
            _inner.WriteAllTextAsync(path, contents, cancellationToken);

        public void FlushToDisk(Stream stream) => _inner.FlushToDisk(stream);

        public void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp) =>
            _inner.SetLastWriteTimeUtc(path, timestamp);

        public DateTimeOffset GetLastWriteTimeUtc(string path) => _inner.GetLastWriteTimeUtc(path);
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
