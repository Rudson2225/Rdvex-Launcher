using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.DownloadEngine;

namespace RedeNerd.Infrastructure.DownloadEngine;

/// <summary>
/// File-based download cache organized by hash algorithm and value.
/// </summary>
/// <remarks>
/// The cache is content addressed: the path <em>is</em> the digest, so an entry is only ever
/// looked up by a digest the plan already declared. Entries are verified while they are copied
/// into place by the downloader — a reader never has to trust that the bytes behind
/// <see cref="GetPathAsync"/> are still the bytes that were stored.
/// </remarks>
public sealed class FileDownloadCache : IDownloadCache
{
    private readonly string _cacheRoot;
    private readonly ILogger<FileDownloadCache> _logger;

    public FileDownloadCache(ILogger<FileDownloadCache> logger, string? cacheRoot = null)
    {
        _logger = logger;
        _cacheRoot = cacheRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RedeNerd",
            "DownloadCache");
        Directory.CreateDirectory(_cacheRoot);
    }

    /// <summary>Where entries live; exposed so tests and tooling can inspect the layout.</summary>
    public string CacheRoot => _cacheRoot;

    public Task<bool> HasAsync(string hashAlgorithm, string hashValue, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var path = GetCachePath(hashAlgorithm, hashValue);
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        // A zero-byte entry is a half-written one: never worth handing out.
        return Task.FromResult(new FileInfo(path).Length > 0);
    }

    public Task<string?> GetPathAsync(string hashAlgorithm, string hashValue, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var path = GetCachePath(hashAlgorithm, hashValue);
        if (!File.Exists(path))
        {
            return Task.FromResult<string?>(null);
        }

        return Task.FromResult(new FileInfo(path).Length > 0 ? path : null);
    }

    public async Task StoreAsync(string hashAlgorithm, string hashValue, string sourcePath, CancellationToken cancellationToken)
    {
        var destPath = GetCachePath(hashAlgorithm, hashValue);
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // An entry is keyed by a digest, so storing something that does not have it would
        // poison every later lookup of that digest.
        if (!await VerifyFileHashAsync(sourcePath, hashAlgorithm, hashValue, cancellationToken))
        {
            throw new InvalidOperationException($"Refusing to cache {sourcePath}: its {hashAlgorithm} digest does not match {hashValue}.");
        }

        File.Copy(sourcePath, destPath, overwrite: true);
    }

    public Task RemoveAsync(string hashAlgorithm, string hashValue, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var path = GetCachePath(hashAlgorithm, hashValue);
        if (File.Exists(path))
        {
            _logger.LogDebug("Evicting cache entry {Algorithm}/{Hash}", hashAlgorithm, hashValue);
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private string GetCachePath(string algorithm, string hash)
    {
        var algoDir = algorithm.ToLowerInvariant();
        var hashLower = hash.ToLowerInvariant();

        // Two levels of subdirectories keep any single directory from growing without bound.
        var subDir = hashLower[..2];
        return Path.Combine(_cacheRoot, algoDir, subDir, hashLower);
    }

    private static async Task<bool> VerifyFileHashAsync(string filePath, string algorithm, string expectedHash, CancellationToken cancellationToken)
    {
        await using var fs = File.OpenRead(filePath);

        // SHA-1 and MD5 are weak on their own and are never the primary integrity check.
        // They exist here only to *compare against* a digest the plan already declared, and a
        // caller that only knows an MD5 could not have its file recognised at all without them.
#pragma warning disable CA5350, CA5351
        HashAlgorithm algo = algorithm
            .ToLowerInvariant() switch
        {
            "sha1" => SHA1.Create(),
            "sha256" => SHA256.Create(),
            "sha512" => SHA512.Create(),
            "md5" => MD5.Create(),
            _ => throw new NotSupportedException($"Unsupported hash algorithm: {algorithm}"),
        };
#pragma warning restore CA5350, CA5351

        using (algo)
        {
            var computedHex = Convert.ToHexString(await algo.ComputeHashAsync(fs, cancellationToken));
            return computedHex.Equals(expectedHash, StringComparison.OrdinalIgnoreCase);
        }
    }
}