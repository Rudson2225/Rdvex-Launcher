namespace RedeNerd.Application.DownloadEngine;

/// <summary>
/// The download cache, addressed by digest rather than by URL.
///
/// The path <em>is</em> the digest, so an entry is only ever looked up by a hash the
/// plan already declared. Nothing here takes a URL: a cache keyed by URL would serve
/// one project's file for another's, because providers reuse URLs across versions
/// while their content hashes differ.
/// </summary>
public interface IDownloadCache
{
    /// <summary>
    /// Reports whether an entry for this digest exists.
    /// </summary>
    /// <param name="hashAlgorithm">Provider's algorithm name, e.g. "sha512" or "md5".</param>
    /// <param name="hashValue">Lower-case hex digest.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when an entry is present.</returns>
    Task<bool> HasAsync(string hashAlgorithm, string hashValue, CancellationToken cancellationToken);

    /// <summary>
    /// Locates a cached entry.
    /// </summary>
    /// <param name="hashAlgorithm">Provider's algorithm name.</param>
    /// <param name="hashValue">Lower-case hex digest.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Absolute path of the entry, or null when it is not cached.</returns>
    Task<string?> GetPathAsync(string hashAlgorithm, string hashValue, CancellationToken cancellationToken);

    /// <summary>
    /// Copies an already-downloaded file into the cache under its own digest.
    /// </summary>
    /// <param name="hashAlgorithm">Provider's algorithm name.</param>
    /// <param name="hashValue">Lower-case hex digest.</param>
    /// <param name="sourcePath">File to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task StoreAsync(string hashAlgorithm, string hashValue, string sourcePath, CancellationToken cancellationToken);

    /// <summary>
    /// Drops an entry. Removing something absent is not an error.
    /// </summary>
    /// <param name="hashAlgorithm">Provider's algorithm name.</param>
    /// <param name="hashValue">Lower-case hex digest.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RemoveAsync(string hashAlgorithm, string hashValue, CancellationToken cancellationToken);
}