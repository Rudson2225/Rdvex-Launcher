using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Hashing;

namespace Rdvex.Launcher.Core.Infrastructure.Downloads;

/// <summary>
/// Execucao de um unico download: cache, resume por Range, retry com backoff,
/// verificacao de tamanho e hash, commit atomico do <c>.partial</c> para o
/// destino final.
///
/// <para>
/// Invariantes: o destino so recebe arquivo ja verificado (partial → valida →
/// move), hash errado apaga o partial e tenta do zero, e cancelamento preserva
/// o partial para retomar depois. Nenhum byte chega ao destino sem prova.
/// </para>
/// </summary>
internal sealed class DownloadRunner
{
    private const string PartialMetadataSuffix = ".meta";

    private readonly HttpClient _httpClient;
    private readonly IFileSystem _fileSystem;
    private readonly IHashVerifier _hashVerifier;
    private readonly IDownloadCache _cache;
    private readonly DownloadOptions _options;
    private readonly ILauncherLog _log;

    public DownloadRunner(
        HttpClient httpClient,
        IFileSystem fileSystem,
        IHashVerifier hashVerifier,
        IDownloadCache cache,
        DownloadOptions options,
        ILauncherLog log)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        _httpClient = httpClient;
        _fileSystem = fileSystem;
        _hashVerifier = hashVerifier;
        _cache = cache;
        _options = options;
        _log = log;
    }

    public async Task<DownloadResultItem> RunAsync(
        DownloadRequest request,
        IDownloadSink? sink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var attempts = 0;

        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelledItem(request, attempts);
            }

            sink?.OnStarted(request.DisplayName ?? request.Url);

            var existing = await TryUseExistingDestinationAsync(request, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                sink?.OnState(DownloadTaskState.Completed);
                return existing;
            }

            if (request.ExpectedHash is not null)
            {
                var cached = await TryMaterializeFromCacheAsync(request, sink, cancellationToken).ConfigureAwait(false);
                if (cached is not null)
                {
                    sink?.OnState(DownloadTaskState.Completed);
                    return cached;
                }
            }

            var item = await DownloadWithRetriesAsync(request, sink, cancellationToken).ConfigureAwait(false);
            attempts = item.Attempts;
            return item;
        }
        catch (OperationCanceledException)
        {
            return CancelledItem(request, attempts);
        }
        catch (LauncherException exception)
        {
            return FailedItem(request, exception.Code, exception.Message, attempts);
        }
        catch (Exception exception)
        {
            var mapped = LauncherException.From(exception, "download");
            return FailedItem(request, mapped.Code, mapped.Message, attempts);
        }
    }

    /// <summary>Destino ja la e integro? Consumo zero de rede.</summary>
    private async Task<DownloadResultItem?> TryUseExistingDestinationAsync(
        DownloadRequest request,
        CancellationToken cancellationToken)
    {
        if (!_fileSystem.FileExists(request.DestinationPath))
        {
            return null;
        }

        var length = _fileSystem.GetFileLength(request.DestinationPath);

        if (request.ExpectedHash is { } expected)
        {
            var actual = await _hashVerifier.ComputeFileAsync(request.DestinationPath, expected.Algorithm, cancellationToken)
                .ConfigureAwait(false);

            if (actual.Hex.Equals(expected.Hex, StringComparison.Ordinal))
            {
                return Succeeded(request, DownloadOutcome.AlreadyPresent, bytes: 0, attempts: 0);
            }

            _log.Warning(
                "download",
                $"Destino existente nao bate com o hash; sera substituido: {request.DisplayName ?? request.DestinationPath}");

            _fileSystem.DeleteFile(request.DestinationPath);
            return null;
        }

        if (request.ExpectedSize > 0 && length == request.ExpectedSize)
        {
            return Succeeded(request, DownloadOutcome.AlreadyPresent, bytes: 0, attempts: 0);
        }

        // Sem hash e sem tamanho compativel, o arquivo nao serve como prova de nada.
        _fileSystem.DeleteFile(request.DestinationPath);
        return null;
    }

    private async Task<DownloadResultItem?> TryMaterializeFromCacheAsync(
        DownloadRequest request,
        IDownloadSink? sink,
        CancellationToken cancellationToken)
    {
        var key = request.ExpectedHash!.Value;
        var cachedPath = await _cache.TryGetAsync(key, cancellationToken).ConfigureAwait(false);
        if (cachedPath is null)
        {
            return null;
        }

        try
        {
            EnsureParentDirectory(request.DestinationPath);
            var tempPath = request.DestinationPath + ".fromcache";
            _fileSystem.CopyFile(cachedPath, tempPath, overwrite: true);
            _fileSystem.MoveFile(tempPath, request.DestinationPath, overwrite: true);
            sink?.OnState(DownloadTaskState.Completed);

            // Contabilizado como transferido para a UI, embora a rede nao tenha
            // visto nada: o jogador espera esse arquivo no total.
            return Succeeded(request, DownloadOutcome.FromCache, request.ExpectedSize, attempts: 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning(
                "download",
                $"Falha ao materializar do cache; baixando da rede: {exception.GetType().Name}",
                new Dictionary<string, object?> { ["key"] = key.ToString() });
            return null;
        }
    }

    private async Task<DownloadResultItem> DownloadWithRetriesAsync(
        DownloadRequest request,
        IDownloadSink? sink,
        CancellationToken cancellationToken)
    {
        var maxAttempts = Math.Max(1, request.MaxAttempts ?? _options.DefaultMaxAttempts);
        var candidates = request.CandidateUrls().ToList();
        AttemptResult? last = null;
        var attempts = 0;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            attempts = attempt;

            foreach (var url in candidates)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return CancelledItem(request, attempt);
                }

                var result = await AttemptAsync(request, url, sink, cancellationToken).ConfigureAwait(false);
                if (result.Outcome is AttemptOutcome.Success or AttemptOutcome.Fatal or AttemptOutcome.Cancelled)
                {
                    return result.Item! with { Attempts = attempt };
                }

                last = result;
            }

            if (attempt >= maxAttempts)
            {
                break;
            }

            var delay = ComputeBackoff(attempt, last?.RetryAfter);
            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return CancelledItem(request, attempt);
            }
        }

        return last?.Item is { } finalItem
            ? finalItem with { Attempts = attempts }
            : FailedItem(request, LauncherErrorCode.Unknown, "Download sem resultado.", attempts);
    }

    private TimeSpan ComputeBackoff(int attempt, TimeSpan? retryAfter)
    {
        var exponential = TimeSpan.FromTicks((long)(_options.BackoffBaseDelay.Ticks * Math.Pow(2, attempt - 1)));
        var capped = exponential > _options.BackoffMaxDelay ? _options.BackoffMaxDelay : exponential;

        // Full jitter: dois clientes esperando o mesmo 503 nao voltam juntos.
        var jittered = TimeSpan.FromMilliseconds(
            Math.Max(100, capped.TotalMilliseconds * Random.Shared.NextDouble()));

        if (retryAfter is { } serverWait && serverWait > jittered)
        {
            return serverWait;
        }

        return jittered;
    }

    private async Task<AttemptResult> AttemptAsync(
        DownloadRequest request,
        string url,
        IDownloadSink? sink,
        CancellationToken cancellationToken)
    {
        EnsureParentDirectory(request.DestinationPath);
        var partialPath = request.DestinationPath + ".partial";
        var metadataPath = PartialMetadataPath(partialPath);
        var resumeOffset = _fileSystem.FileExists(partialPath) ? _fileSystem.GetFileLength(partialPath) : 0;
        var partialMetadata = resumeOffset > 0
            ? await TryReadPartialMetadataAsync(metadataPath, cancellationToken).ConfigureAwait(false)
            : null;

        if (resumeOffset == 0)
        {
            DeleteIfExists(metadataPath);
        }

        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptCts.CancelAfter(_options.RequestTimeout);

        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        if (resumeOffset > 0)
        {
            message.Headers.Range = new RangeHeaderValue(resumeOffset, null);
            ApplyIfRange(message, partialMetadata);
        }

        HttpResponseMessage? response = null;
        try
        {
            sink?.OnState(DownloadTaskState.Running);
            response = await _httpClient
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token)
                .ConfigureAwait(false);

            if ((int)response.StatusCode == 416 && resumeOffset > 0)
            {
                DiscardPartial(partialPath);
                return AttemptResult.Retryable(request, LauncherErrorCode.NetworkError, "Range invalido; recomecando do zero.", null);
            }

            if (!response.IsSuccessStatusCode)
            {
                var (code, retryable) = ClassifyStatusCode(response.StatusCode);
                var detail = $"HTTP {(int)response.StatusCode} ao baixar {request.DisplayName ?? request.Url}";

                if (!retryable)
                {
                    return AttemptResult.Fatal(FailedItem(request, code, detail, 0));
                }

                return AttemptResult.Retryable(request, code, detail, ParseRetryAfter(response));
            }

            var append = false;
            if (resumeOffset > 0)
            {
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    append = true;
                }
                else
                {
                    // O servidor ignorou o Range: o parcial nao e confiavel aqui.
                    DiscardPartial(partialPath);
                    resumeOffset = 0;
                    partialMetadata = null;
                }
            }

            // Guarda os validadores do corpo que esta sendo gravado: se este
            // attempt for interrompido, o proximo resume prova a origem do
            // parcial com If-Range.
            await PersistPartialMetadataAsync(
                metadataPath,
                response,
                append ? partialMetadata : null,
                cancellationToken).ConfigureAwait(false);

            attemptCts.CancelAfter(_options.StallTimeout);

            await using var contentStream = await response.Content.ReadAsStreamAsync(attemptCts.Token).ConfigureAwait(false);
            await using var output = append ? _fileSystem.OpenAppend(partialPath) : _fileSystem.OpenCreate(partialPath);

            using var hasher = request.ExpectedHash is { } expectedHash
                ? IncrementalHash.CreateHash(HashAlgorithmNameFor(expectedHash.Algorithm))
                : null;

            if (append && hasher is not null && resumeOffset > 0)
            {
                await SeedHashFromPartialAsync(partialPath, hasher, resumeOffset, cancellationToken).ConfigureAwait(false);
            }

            var (written, downloadedThisAttempt) = await CopyToPartialAsync(
                contentStream,
                output,
                hasher,
                resumeOffset,
                sink,
                attemptCts,
                cancellationToken).ConfigureAwait(false);

            _fileSystem.FlushToDisk(output);
            sink?.OnState(DownloadTaskState.Verifying);

            if (request.ExpectedSize > 0 && written != request.ExpectedSize)
            {
                DiscardPartial(partialPath);
                return AttemptResult.Retryable(
                    request,
                    LauncherErrorCode.HashMismatch,
                    $"Tamanho recebido ({written}) diferente do esperado ({request.ExpectedSize}).",
                    null);
            }

            if (request.ExpectedHash is { } hashKey && hasher is not null)
            {
                var actualHex = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (!hashKey.Matches(actualHex))
                {
                    DiscardPartial(partialPath);
                    return AttemptResult.Retryable(
                        request,
                        LauncherErrorCode.HashMismatch,
                        $"Hash diferente do esperado para {request.DisplayName ?? request.Url}.",
                        null);
                }
            }

            DeleteIfExists(metadataPath);
            _fileSystem.MoveFile(partialPath, request.DestinationPath, overwrite: true);
            await StoreInCacheSafeAsync(request, cancellationToken).ConfigureAwait(false);

            sink?.OnState(DownloadTaskState.Completed);
            return AttemptResult.Succeeded(Succeeded(request, DownloadOutcome.Completed, downloadedThisAttempt, 0));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return AttemptResult.Cancelled(CancelledItem(request, 0));
        }
        catch (OperationCanceledException)
        {
            return AttemptResult.Retryable(request, LauncherErrorCode.Timeout, $"Tempo esgotado baixando {request.DisplayName ?? url}.", null);
        }
        catch (HttpRequestException exception)
        {
            return AttemptResult.Retryable(
                request,
                LauncherErrorCode.NetworkError,
                $"Falha de rede ao baixar {request.DisplayName ?? url}: {exception.Message}",
                null);
        }
        catch (IOException exception)
        {
            var code = IsDiskFull(exception) ? LauncherErrorCode.DiskError : LauncherErrorCode.IoError;
            return AttemptResult.Retryable(request, code, $"Falha de IO ao gravar {request.DisplayName ?? url}: {exception.Message}", null);
        }
        catch (TimeoutException exception)
        {
            return AttemptResult.Retryable(request, LauncherErrorCode.Timeout, exception.Message, null);
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static string PartialMetadataPath(string partialPath) => partialPath + PartialMetadataSuffix;

    /// <summary>
    /// Validadores HTTP do parcial. O sidecar existe apenas enquanto o corpo
    /// local pode ser retomado; ele viaja junto com o parcial.
    /// </summary>
    private sealed record PartialMetadata(string? ETag, string? LastModified);

    private async Task<PartialMetadata?> TryReadPartialMetadataAsync(
        string metadataPath,
        CancellationToken cancellationToken)
    {
        if (!_fileSystem.FileExists(metadataPath))
        {
            return null;
        }

        try
        {
            var json = await _fileSystem.ReadAllTextAsync(metadataPath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PartialMetadata>(json);
        }
        catch (JsonException)
        {
            // Sidecar corrompido nao invalida o parcial: sem validador, o
            // resume segue apenas com Range.
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task PersistPartialMetadataAsync(
        string metadataPath,
        HttpResponseMessage response,
        PartialMetadata? previous,
        CancellationToken cancellationToken)
    {
        var etag = response.Headers.ETag is { IsWeak: false } strongEtag ? strongEtag.ToString() : null;
        var lastModified = response.Content.Headers.LastModified?.ToString("O", CultureInfo.InvariantCulture);

        // 206 sem validadores: os do sidecar anterior continuam valendo (o
        // servidor acabou de aceitar o If-Range com eles).
        var metadata = etag is null && lastModified is null
            ? previous
            : new PartialMetadata(etag ?? previous?.ETag, lastModified ?? previous?.LastModified);

        if (metadata is null)
        {
            DeleteIfExists(metadataPath);
            return;
        }

        try
        {
            await _fileSystem
                .WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(metadata), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (IOException)
        {
            // O sidecar e otimizacao: falhar ao grava-lo nao invalida o corpo.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void ApplyIfRange(HttpRequestMessage message, PartialMetadata? metadata)
    {
        if (metadata is null)
        {
            return;
        }

        // If-Range exige validador forte: ETag fraco (W/"...") nao serve.
        if (metadata.ETag is { Length: > 0 } etagText
            && EntityTagHeaderValue.TryParse(etagText, out var etag)
            && !etag.IsWeak)
        {
            message.Headers.IfRange = new RangeConditionHeaderValue(etag);
            return;
        }

        if (metadata.LastModified is { Length: > 0 } lastModifiedText
            && DateTimeOffset.TryParse(
                lastModifiedText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var lastModified))
        {
            message.Headers.IfRange = new RangeConditionHeaderValue(lastModified);
        }
    }

    private void DiscardPartial(string partialPath)
    {
        DeleteIfExists(partialPath);
        DeleteIfExists(PartialMetadataPath(partialPath));
    }

    private void DeleteIfExists(string path)
    {
        if (_fileSystem.FileExists(path))
        {
            _fileSystem.DeleteFile(path);
        }
    }

    private async Task<(long Written, long Downloaded)> CopyToPartialAsync(
        Stream contentStream,
        Stream output,
        IncrementalHash? hasher,
        long resumeOffset,
        IDownloadSink? sink,
        CancellationTokenSource attemptCts,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[_options.BufferSize];
        var stopwatch = Stopwatch.StartNew();
        var written = resumeOffset;
        var downloaded = 0L;

        while (true)
        {
            int read;
            try
            {
                read = await contentStream.ReadAsync(buffer.AsMemory(), attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Leitura estancada: nenhum dado recebido dentro da janela de estouro.");
            }

            if (read == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), attemptCts.Token).ConfigureAwait(false);
            hasher?.AppendData(buffer, 0, read);
            written += read;
            downloaded += read;
            sink?.OnBytes(read);

            if (stopwatch.Elapsed > _options.DownloadTimeout)
            {
                throw new TimeoutException($"Download excedeu o teto de {_options.DownloadTimeout}.");
            }

            // Reinicia a janela de estouro a cada chunk lido.
            attemptCts.CancelAfter(_options.StallTimeout);
        }

        return (written, downloaded);
    }

    private async Task SeedHashFromPartialAsync(string partialPath, IncrementalHash hasher, long length, CancellationToken cancellationToken)
    {
        await using var partialStream = _fileSystem.OpenRead(partialPath);
        var buffer = new byte[_options.BufferSize];
        var remaining = length;

        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = await partialStream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            hasher.AppendData(buffer, 0, read);
            remaining -= read;
        }
    }

    private async Task StoreInCacheSafeAsync(DownloadRequest request, CancellationToken cancellationToken)
    {
        if (request.ExpectedHash is not { } key)
        {
            return;
        }

        try
        {
            await _cache.PutAsync(request.DestinationPath, key, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // O arquivo ja esta no destino e verificado; cache e otimizacao.
        }
        catch (LauncherException exception)
        {
            _log.Warning("download", $"Nao foi possivel arquivar no cache: {exception.Message}");
        }
        catch (IOException exception)
        {
            _log.Warning("download", $"Nao foi possivel arquivar no cache: {exception.Message}");
        }
    }

    private void EnsureParentDirectory(string destinationPath)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            _fileSystem.CreateDirectory(directory);
        }
    }

    private static HashAlgorithmName HashAlgorithmNameFor(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Sha512 => HashAlgorithmName.SHA512,
        _ => HashAlgorithmName.SHA256,
    };

    private static (LauncherErrorCode Code, bool Retryable) ClassifyStatusCode(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => (LauncherErrorCode.AuthenticationError, false),
        HttpStatusCode.NotFound or HttpStatusCode.Gone => (LauncherErrorCode.NotFound, false),
        HttpStatusCode.RequestTimeout => (LauncherErrorCode.Timeout, true),
        HttpStatusCode.TooManyRequests => (LauncherErrorCode.NetworkError, true),
        _ when (int)statusCode >= 500 => (LauncherErrorCode.NetworkError, true),
        _ when (int)statusCode >= 400 => (LauncherErrorCode.NetworkError, false),
        _ => (LauncherErrorCode.NetworkError, false),
    };

    private static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static bool IsDiskFull(IOException exception)
    {
        const int UnixNoSpaceLeft = 28;
        const int WindowsDiskFull = 112;
        const int WindowsHandleDiskFull = 39;

        return exception.HResult is UnixNoSpaceLeft or WindowsDiskFull or WindowsHandleDiskFull;
    }

    private static DownloadResultItem Succeeded(DownloadRequest request, DownloadOutcome outcome, long bytes, int attempts) =>
        new() { Request = request, Outcome = outcome, BytesTransferred = bytes, Attempts = attempts };

    private static DownloadResultItem FailedItem(DownloadRequest request, LauncherErrorCode code, string message, int attempts) =>
        new()
        {
            Request = request,
            Outcome = DownloadOutcome.Failed,
            ErrorCode = code,
            ErrorMessage = message,
            Attempts = attempts,
        };

    private static DownloadResultItem CancelledItem(DownloadRequest request, int attempts) =>
        new()
        {
            Request = request,
            Outcome = DownloadOutcome.Cancelled,
            ErrorCode = LauncherErrorCode.Cancelled,
            ErrorMessage = "Download cancelado.",
            Attempts = attempts,
        };

    private enum AttemptOutcome
    {
        Success,
        Retryable,
        Fatal,
        Cancelled,
    }

    private sealed record AttemptResult(AttemptOutcome Outcome, DownloadResultItem? Item, TimeSpan? RetryAfter)
    {
        public static AttemptResult Succeeded(DownloadResultItem item) => new(AttemptOutcome.Success, item, null);

        public static AttemptResult Fatal(DownloadResultItem item) => new(AttemptOutcome.Fatal, item, null);

        public static AttemptResult Cancelled(DownloadResultItem item) => new(AttemptOutcome.Cancelled, item, null);

        public static AttemptResult Retryable(
            DownloadRequest request,
            LauncherErrorCode code,
            string message,
            TimeSpan? retryAfter) =>
            new(AttemptOutcome.Retryable, FailedItem(request, code, message, 0), retryAfter);
    }
}
