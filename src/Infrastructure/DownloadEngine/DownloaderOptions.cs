using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.DownloadEngine;

/// <summary>
/// Options for the downloader.
/// </summary>
public sealed class DownloaderOptions
{
    public static readonly string SectionName = "DownloadEngine";

    /// <summary>Budget for connecting and receiving the response headers.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Budget for the whole transfer, headers included.</summary>
    public TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromHours(2);

    public int BufferSize { get; set; } = 81920;

    /// <summary>Minimum sustained throughput over a stall window; 0 disables the check.</summary>
    public long MinimumSpeedBytesPerSecond { get; set; } = 1024;

    /// <summary>A window with no progress (or below the floor) is a stalled transfer.</summary>
    public TimeSpan StallTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Total attempts, including the first one. Mirrors consume attempts too.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Base of the exponential backoff before the first retry.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Ceiling for the backoff, <c>Retry-After</c> included.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Downloads files with streaming, resume, digest verification, retry with backoff,
/// mirror failover and an atomic move into place.
/// </summary>
public sealed class HttpDownloader : IDownloader
{
    private readonly HttpClient _httpClient;
    private readonly DownloaderOptions _options;
    private readonly IDownloadCache _cache;
    private readonly ILogger<HttpDownloader> _logger;

    public HttpDownloader(
        HttpClient httpClient,
        IOptions<DownloaderOptions> options,
        IDownloadCache cache,
        ILogger<HttpDownloader> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _cache = cache;
        _logger = logger;
    }

    public async Task<bool> DownloadAsync(
        DownloadItem item,
        string destinationRoot,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(destinationRoot);

        var fullRoot = Path.GetFullPath(destinationRoot);
        var fullDest = Path.GetFullPath(Path.Combine(destinationRoot, item.Path));

        if (!IsWithin(fullRoot, fullDest))
        {
            _logger.LogError("Path traversal attempt blocked: {DestinationPath}", item.Path);
            return false;
        }

        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        // A caller that already holds the file hands it over: verified, never re-fetched.
        if (!string.IsNullOrWhiteSpace(item.LocalPath))
        {
            return await PlaceLocalFileAsync(item, item.LocalPath!, fullDest, cancellationToken);
        }

        var origins = BuildOrigins(item);
        if (origins.Count == 0)
        {
            _logger.LogError("Invalid download item {Path}: missing URL", item.Path);
            return false;
        }

        if (await TryUseCacheAsync(item, fullDest, cancellationToken))
        {
            _logger.LogInformation("Item {Path} served from the download cache", item.Path);
            return true;
        }

        var partialPath = fullDest + ".partial";
        var rejectedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var attempt = 1; ; attempt++)
        {
            var available = origins.Where(origin => !rejectedOrigins.Contains(origin)).ToList();
            if (available.Count == 0)
            {
                _logger.LogError("Every origin for {Path} was rejected", item.Path);
                return false;
            }

            // Attempts rotate over the origins that are still standing, so a dead primary
            // costs at most one attempt before the next mirror is tried.
            var origin = available[(attempt - 1) % available.Count];

            try
            {
                return await AttemptAsync(item, origin, fullDest, partialPath, progress, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Download cancelled for {Path}", item.Path);
                throw;
            }
            catch (OriginRejectedException ex)
            {
                rejectedOrigins.Add(ex.Origin);
                _logger.LogError("Origin {Origin} rejected {Path}: {Status}", ex.Origin, item.Path, ex.Status);

                if (attempt >= _options.MaxAttempts)
                {
                    return false;
                }

                // Failover, not a retry: the next origin is tried without waiting.
            }
            catch (TransientDownloadException ex)
            {
                if (!await BackoffAsync(item, partialPath, attempt, ex.Message, ex.RetryAfter, cancellationToken))
                {
                    return false;
                }
            }
            catch (OperationCanceledException ex)
            {
                // The deadlines are ours, not the caller's: an elapsed budget is retryable.
                if (!await BackoffAsync(item, partialPath, attempt, ex.Message, null, cancellationToken))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException)
            {
                if (!await BackoffAsync(item, partialPath, attempt, ex.Message, null, cancellationToken))
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Download failed permanently for {Path}", item.Path);
                TryDelete(partialPath);
                return false;
            }
        }
    }

    private async Task<bool> AttemptAsync(
        DownloadItem item,
        string origin,
        string fullDest,
        string partialPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var existingBytes = 0L;
        if (File.Exists(partialPath))
        {
            var length = new FileInfo(partialPath).Length;

            if (item.Size > 0 && length > item.Size)
            {
                _logger.LogWarning("Discarding oversized partial for {Path}: {Length} bytes, expected {Size}", item.Path, length, item.Size);
                TryDelete(partialPath);
                length = 0;
            }
            else if (item.Size > 0 && length == item.Size)
            {
                // The partial already holds the whole file; it only needs to be checked.
                var complete = await VerifyFileAsync(partialPath, item, cancellationToken);
                if (Disposition(item, complete, "the partial file", partialPath))
                {
                    File.Move(partialPath, fullDest, overwrite: true);
                    await StoreInCacheAsync(item, fullDest, cancellationToken);
                    return true;
                }

                TryDelete(partialPath);
                length = 0;
            }

            existingBytes = length;
            if (existingBytes > 0)
            {
                _logger.LogInformation("Resuming {Path} from byte {Bytes}", item.Path, existingBytes);
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, origin);
        request.Headers.Accept.ParseAdd("*/*");
        if (existingBytes > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existingBytes, null);
        }

        using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        totalCts.CancelAfter(_options.DownloadTimeout);

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token);
        requestCts.CancelAfter(_options.RequestTimeout);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestCts.Token);
        var status = response.StatusCode;

        if (status == HttpStatusCode.NotModified)
        {
            // We sent no validator, so the origin had nothing to be "not modified" about.
            throw new TransientDownloadException($"origin answered 304 without a validator", null);
        }

        if (status == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
        {
            // The partial no longer matches what the origin will serve: drop it and ask again
            // without a Range header. The second pass cannot 416 again (nothing to resume), so
            // the recursion is bounded by construction.
            _logger.LogWarning("Range not satisfiable for {Path}; restarting from zero", item.Path);
            TryDelete(partialPath);
            return await AttemptAsync(item, origin, fullDest, partialPath, progress, cancellationToken);
        }

        if (IsTransientStatus(status))
        {
            throw new TransientDownloadException(
                $"origin answered {(int)status} {status}",
                RetryAfter(response));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new OriginRejectedException(origin, status, $"origin answered {(int)status} {status}");
        }

        var resumed = existingBytes > 0 && status == HttpStatusCode.PartialContent;
        if (existingBytes > 0 && !resumed)
        {
            // The origin ignored the Range header and is re-sending the whole file: appending
            // would splice two unrelated byte ranges together.
            _logger.LogInformation("Origin ignored the Range header for {Path}; restarting from zero", item.Path);
            TryDelete(partialPath);
            existingBytes = 0;
        }

        var contentLength = response.Content.Headers.ContentLength;
        var declaredTotal = contentLength.HasValue
            ? (resumed ? existingBytes + contentLength.Value : contentLength.Value)
            : item.Size;
        if (declaredTotal <= 0)
        {
            declaredTotal = -1;
        }

        var targets = VerificationTargets(item);
        using var digests = DigestWriter.Create(targets);

        long totalRead;
        {
            await using var responseStream = await response.Content.ReadAsStreamAsync(totalCts.Token);
            await using var fileStream = new FileStream(
                partialPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.None,
                _options.BufferSize,
                useAsync: true);

            var buffer = new byte[_options.BufferSize];
            var startTime = DateTimeOffset.UtcNow;
            var windowStart = startTime;
            long windowBytes = 0;
            totalRead = 0;

            while (true)
            {
                int bytesRead;
                try
                {
                    using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token);
                    stallCts.CancelAfter(_options.StallTimeout);
                    bytesRead = await responseStream.ReadAsync(buffer, stallCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TransientDownloadException(
                        totalCts.IsCancellationRequested
                            ? $"transfer exceeded the {_options.DownloadTimeout} budget"
                            : $"no data received for {_options.StallTimeout}",
                        null);
                }

                if (bytesRead == 0)
                {
                    break;
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), totalCts.Token);
                totalRead += bytesRead;
                windowBytes += bytesRead;

                // The digest covers every byte of a file this attempt writes from scratch. A
                // resumed partial keeps a prefix this instance never saw, so that path verifies
                // the finished file instead (see below).
                digests.Update(buffer, bytesRead);

                var now = DateTimeOffset.UtcNow;
                var elapsedSeconds = (now - startTime).TotalSeconds;
                var bytesPerSecond = elapsedSeconds > 0 ? totalRead / elapsedSeconds : 0;
                var currentTotal = existingBytes + totalRead;
                var remaining = item.Size - currentTotal;

                progress?.Report(new DownloadProgress
                {
                    Path = item.Path,
                    BytesReceived = currentTotal,
                    TotalBytes = item.Size,
                    BytesPerSecond = bytesPerSecond,
                    EstimatedTimeRemaining = bytesPerSecond > 0 && remaining > 0
                        ? TimeSpan.FromSeconds(remaining / bytesPerSecond)
                        : TimeSpan.Zero,
                    State = DownloadState.Running,
                });

                var window = now - windowStart;
                if (window >= _options.StallTimeout && _options.MinimumSpeedBytesPerSecond > 0)
                {
                    var windowSpeed = windowBytes / window.TotalSeconds;
                    if (windowSpeed < _options.MinimumSpeedBytesPerSecond)
                    {
                        throw new TransientDownloadException(
                            $"sustained {windowSpeed:F0} B/s is below the {_options.MinimumSpeedBytesPerSecond} B/s floor",
                            null);
                    }

                    windowStart = now;
                    windowBytes = 0;
                }
            }
        }

        var receivedTotal = existingBytes + totalRead;
        if (declaredTotal > 0 && receivedTotal < declaredTotal)
        {
            throw new TransientDownloadException(
                $"origin closed the transfer early: {receivedTotal} of {declaredTotal} bytes",
                null);
        }

        // Resumed files are verified by re-reading them: the digest has to cover the prefix
        // that was downloaded before this attempt started.
        var outcome = existingBytes == 0
            ? Evaluate(targets, digests.Finish())
            : await VerifyFileAsync(partialPath, item, cancellationToken);

        if (!Disposition(item, outcome, "the download", partialPath))
        {
            return false;
        }

        // The streams are out of scope here, so the move never races an open handle.
        File.Move(partialPath, fullDest, overwrite: true);
        await StoreInCacheAsync(item, fullDest, cancellationToken);

        _logger.LogInformation("Downloaded {Path} ({Bytes} bytes)", item.Path, receivedTotal);
        return true;
    }

    /// <summary>
    /// Copies <paramref name="sourcePath"/> into place in a single pass, digesting as it goes,
    /// and applies the item's verification policy to the result.
    /// </summary>
    private async Task<bool> CopyAndVerifyAsync(
        string sourcePath,
        string partialPath,
        DownloadItem item,
        string where,
        CancellationToken cancellationToken)
    {
        var targets = VerificationTargets(item);
        VerificationOutcome outcome;

        {
            await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, _options.BufferSize, useAsync: true);
            await using var destination = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, _options.BufferSize, useAsync: true);
            using var digests = DigestWriter.Create(targets);

            var buffer = new byte[_options.BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                digests.Update(buffer, read);
            }

            outcome = Evaluate(targets, digests.Finish());
        }

        return Disposition(item, outcome, where, partialPath);
    }

    private async Task<bool> PlaceLocalFileAsync(
        DownloadItem item,
        string localPath,
        string fullDest,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(localPath))
        {
            _logger.LogError("Local source {LocalPath} for {Path} does not exist", localPath, item.Path);
            return false;
        }

        var partialPath = fullDest + ".partial";
        try
        {
            if (!await CopyAndVerifyAsync(localPath, partialPath, item, "the local source", cancellationToken))
            {
                return false;
            }

            File.Move(partialPath, fullDest, overwrite: true);
            await StoreInCacheAsync(item, fullDest, cancellationToken);
            _logger.LogInformation("Placed {Path} from local source {LocalPath}", item.Path, localPath);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not place {Path} from {LocalPath}", item.Path, localPath);
            TryDelete(partialPath);
            return false;
        }
    }

    private async Task<bool> TryUseCacheAsync(DownloadItem item, string destinationPath, CancellationToken cancellationToken)
    {
        var target = item.VerificationHash;
        var algorithm = target is null ? null : CacheAlgorithmName(target.Algorithm);
        if (algorithm is null)
        {
            // Without a digest there is no content address, so there is nothing to look up.
            return false;
        }

        string? cachedPath;
        try
        {
            cachedPath = await _cache.GetPathAsync(algorithm, target!.Value, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cache lookup failed for {Path}", item.Path);
            return false;
        }

        if (cachedPath is null)
        {
            return false;
        }

        var fullPath = Path.GetFullPath(cachedPath);
        if (string.Equals(fullPath, destinationPath, StringComparison.Ordinal))
        {
            return false;
        }

        var partialPath = destinationPath + ".partial";
        try
        {
            if (!await CopyAndVerifyAsync(fullPath, partialPath, item, "the cached copy", cancellationToken))
            {
                // The entry was addressed by a digest it no longer matches: it is corrupt.
                await RemoveFromCacheAsync(algorithm, target!.Value, item, cancellationToken);
                return false;
            }

            File.Move(partialPath, destinationPath, overwrite: true);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Cache entry for {Path} is unusable", item.Path);
            TryDelete(partialPath);
            return false;
        }
    }

    private async Task RemoveFromCacheAsync(
        string algorithm,
        string hashValue,
        DownloadItem item,
        CancellationToken cancellationToken)
    {
        try
        {
            await _cache.RemoveAsync(algorithm, hashValue, cancellationToken);
            _logger.LogWarning("Evicted corrupt cache entry for {Path}", item.Path);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not evict the corrupt cache entry for {Path}", item.Path);
        }
    }

    private async Task StoreInCacheAsync(DownloadItem item, string sourcePath, CancellationToken cancellationToken)
    {
        var target = item.VerificationHash;
        var algorithm = target is null ? null : CacheAlgorithmName(target.Algorithm);
        if (algorithm is null)
        {
            return;
        }

        try
        {
            await _cache.StoreAsync(algorithm, target!.Value, sourcePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The file is already verified and in place: a full cache must not fail the download.
            _logger.LogWarning(ex, "Could not store {Path} in the download cache", item.Path);
        }
    }

    private async Task<bool> BackoffAsync(
        DownloadItem item,
        string partialPath,
        int attempt,
        string reason,
        TimeSpan? retryAfter,
        CancellationToken cancellationToken)
    {
        if (attempt >= _options.MaxAttempts)
        {
            _logger.LogError(
                "Giving up on {Path} after {Attempts} attempts ({Kept} bytes kept for a later resume): {Reason}",
                item.Path,
                attempt,
                ExistingLength(partialPath),
                reason);
            return false;
        }

        var delay = ComputeBackoff(attempt, retryAfter);
        _logger.LogWarning(
            "Transient failure for {Path} (attempt {Attempt} of {Max}), retrying in {Delay}: {Reason}",
            item.Path,
            attempt,
            _options.MaxAttempts,
            delay,
            reason);

        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// Full jitter: a uniform random slice of <c>[0, min(base * 2^(n-1), cap)]</c>, floored by the
    /// origin's <c>Retry-After</c> and never above the cap, so a herd of waiting downloads does
    /// not resume in lockstep.
    /// </summary>
    private TimeSpan ComputeBackoff(int attempt, TimeSpan? retryAfter)
    {
        var ceilingMs = _options.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt - 1, 20));
        ceilingMs = Math.Clamp(ceilingMs, 0d, Math.Max(0d, _options.RetryMaxDelay.TotalMilliseconds));

        var delay = ceilingMs <= 0d
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * ceilingMs);

        if (retryAfter is { } suggested && suggested > delay)
        {
            delay = suggested;
        }

        if (delay > _options.RetryMaxDelay)
        {
            delay = _options.RetryMaxDelay;
        }

        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private async Task<VerificationOutcome> VerifyFileAsync(string path, DownloadItem item, CancellationToken cancellationToken)
    {
        var targets = VerificationTargets(item);
        if (targets.Count == 0)
        {
            return VerificationOutcome.Unverifiable;
        }

        var computed = new Dictionary<FileHash, string>(targets.Count);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, _options.BufferSize, useAsync: true);

        foreach (var target in targets)
        {
            var algorithm = CreateHashAlgorithm(target.Algorithm);
            if (algorithm is null)
            {
                continue;
            }

            using (algorithm)
            {
                // Every digest covers the whole file, so each one starts from the first byte.
                stream.Position = 0;
                var digest = await algorithm.ComputeHashAsync(stream, cancellationToken);
                computed[target] = Convert.ToHexString(digest).ToLowerInvariant();
            }
        }

        return Evaluate(targets, computed);
    }

    /// <summary>
    /// What this content is checked against: every authoritative digest the plan declares, or,
    /// when the provider asserted none, the strongest one we hold (which the policy may only
    /// warn about).
    /// </summary>
    private static List<FileHash> VerificationTargets(DownloadItem item)
    {
        var authoritative = item.Hashes
            .Where(static hash => hash.IsAuthoritative && hash.Strength > 0)
            .ToList();

        if (authoritative.Count > 0)
        {
            return authoritative;
        }

        var strongest = item.VerificationHash;
        return strongest is { Strength: > 0 } ? [strongest] : [];
    }

    private static VerificationOutcome Evaluate(
        List<FileHash> targets,
        Dictionary<FileHash, string> computed)
    {
        if (targets.Count == 0)
        {
            return VerificationOutcome.Unverifiable;
        }

        var checkedAny = false;
        foreach (var target in targets)
        {
            if (!computed.TryGetValue(target, out var actual))
            {
                // This digest could not be produced here (unrecognised algorithm).
                continue;
            }

            checkedAny = true;
            if (!target.Matches(actual))
            {
                return VerificationOutcome.Mismatch;
            }
        }

        return checkedAny ? VerificationOutcome.Verified : VerificationOutcome.Unverifiable;
    }

    /// <summary>
    /// Turns a verification outcome into a decision about the bytes on disk: they are either
    /// usable, usable-with-a-warning, or must be thrown away.
    /// </summary>
    private bool Disposition(DownloadItem item, VerificationOutcome outcome, string where, string? discardPath)
    {
        switch (outcome)
        {
            case VerificationOutcome.Verified:
                return true;

            case VerificationOutcome.Unverifiable:
                _logger.LogWarning(
                    "{Path}: {Where} could not be checked against a digest (policy {Policy})",
                    item.Path,
                    where,
                    item.VerificationPolicy);
                return true;

            default:
                if (item.VerificationPolicy == FileVerificationPolicy.Warn)
                {
                    _logger.LogWarning("{Path}: {Where} failed digest verification, accepted because the policy is Warn", item.Path, where);
                    return true;
                }

                _logger.LogError("{Path}: {Where} failed digest verification (policy {Policy})", item.Path, where, item.VerificationPolicy);
                if (discardPath is not null)
                {
                    TryDelete(discardPath);
                }

                return false;
        }
    }

    private static List<string> BuildOrigins(DownloadItem item)
    {
        var origins = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            origins.Add(item.Url);
        }

        foreach (var mirror in item.Mirrors)
        {
            if (!string.IsNullOrWhiteSpace(mirror) &&
                !origins.Contains(mirror, StringComparer.OrdinalIgnoreCase))
            {
                origins.Add(mirror);
            }
        }

        return origins;
    }

    private static bool IsWithin(string fullRoot, string fullCandidate)
    {
        if (string.Equals(fullRoot, fullCandidate, StringComparison.Ordinal))
        {
            return true;
        }

        // Compared as relative segments, not as a string prefix: "/downloads-evil" does not
        // live under "/downloads".
        var relative = Path.GetRelativePath(fullRoot, fullCandidate);
        return !Path.IsPathRooted(relative)
            && !string.Equals(relative, "..", StringComparison.Ordinal)
            && !relative.StartsWith("..", StringComparison.Ordinal);
    }

    private static bool IsTransientStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.RequestTimeout => true,
        HttpStatusCode.TooManyRequests => true,
        _ => (int)status >= 500,
    };

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static string? CacheAlgorithmName(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Sha512 => "sha512",
        HashAlgorithmKind.Sha256 => "sha256",
        HashAlgorithmKind.Sha1 => "sha1",
        HashAlgorithmKind.Md5 => "md5",
        _ => null,
    };

    // SHA-1 and MD5 are weak on their own and are never used as the primary integrity check.
    // They are computed only to *compare against* a SHA-1 or MD5 that the provider itself
    // published, so that an already-published file can be verified at all: CurseForge's
    // hash types 1 and 2 are exactly these two, and refusing them would silently downgrade
    // those files to "unverifiable". Verification still prefers SHA-512 whenever it is
    // supplied, and a file that arrived intact or did not is the only claim made here.
#pragma warning disable CA5350, CA5351
    private static HashAlgorithm? CreateHashAlgorithm(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Sha1 => SHA1.Create(),
        HashAlgorithmKind.Sha256 => SHA256.Create(),
        HashAlgorithmKind.Sha512 => SHA512.Create(),
        HashAlgorithmKind.Md5 => MD5.Create(),
        _ => null,
    };
#pragma warning restore CA5350, CA5351

    private static long ExistingLength(string path) =>
        File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A partial we cannot delete is a problem for the next attempt, not this one.
        }
    }

    private enum VerificationOutcome
    {
        Verified,
        Unverifiable,
        Mismatch,
    }

    /// <summary>
    /// Keeps one hash algorithm per digest alive while bytes stream past, and yields the
    /// finished digests when the stream is done.
    /// </summary>
    private sealed class DigestWriter : IDisposable
    {
        private readonly List<(FileHash Target, HashAlgorithm Algorithm)> _entries;

        private DigestWriter(List<(FileHash Target, HashAlgorithm Algorithm)> entries)
        {
            _entries = entries;
        }

        public static DigestWriter Create(List<FileHash> targets)
        {
            var entries = new List<(FileHash Target, HashAlgorithm Algorithm)>(targets.Count);
            foreach (var target in targets)
            {
                var algorithm = CreateHashAlgorithm(target.Algorithm);
                if (algorithm is not null)
                {
                    entries.Add((target, algorithm));
                }
            }

            return new DigestWriter(entries);
        }

        public void Update(byte[] buffer, int count)
        {
            foreach (var (_, algorithm) in _entries)
            {
                algorithm.TransformBlock(buffer, 0, count, null, 0);
            }
        }

        public Dictionary<FileHash, string> Finish()
        {
            var computed = new Dictionary<FileHash, string>(_entries.Count);
            foreach (var (target, algorithm) in _entries)
            {
                algorithm.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                computed[target] = Convert.ToHexString(algorithm.Hash!).ToLowerInvariant();
            }

            return computed;
        }

        public void Dispose()
        {
            foreach (var (_, algorithm) in _entries)
            {
                algorithm.Dispose();
            }
        }
    }

    /// <summary>The origin answered with a status that another origin might answer differently.</summary>
    private sealed class OriginRejectedException : Exception
    {
        public OriginRejectedException(string origin, HttpStatusCode status, string message)
            : base(message)
        {
            Origin = origin;
            Status = status;
        }

        public string Origin { get; }

        public HttpStatusCode Status { get; }
    }

    /// <summary>A failure that deserves another attempt: a status, a deadline or a broken pipe.</summary>
    private sealed class TransientDownloadException : Exception
    {
        public TransientDownloadException(string message, TimeSpan? retryAfter)
            : base(message)
        {
            RetryAfter = retryAfter;
        }

        public TimeSpan? RetryAfter { get; }
    }
}
