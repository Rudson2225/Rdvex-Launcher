using System.Security.Cryptography;

namespace RedeNerd.Application.Abstractions;

/// <summary>
/// The file system, as the engines need it.
///
/// This is not ceremony. Archive extraction, atomic directory swaps and
/// hash-while-writing all depend on behaviours <see cref="File"/> and
/// <see cref="Directory"/> do not give you portably (symlink detection, link
/// counts, flushing to disk, exclusive access), and a "delete only what we created"
/// policy is impossible to enforce when deletion is a static method call.
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken);

    Stream OpenRead(string path);

    Task<Stream> OpenWriteAsync(string path, CancellationToken cancellationToken);

    Stream OpenWrite(string path);

    long GetFileLength(string path);

    IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive);

    IReadOnlyList<string> EnumerateDirectories(string path);

    void DeleteFile(string path);

    void DeleteDirectory(string path, bool recursive);

    void MoveFile(string source, string destination, bool overwrite);

    void MoveDirectory(string source, string destination);

    /// <summary>Copy preserving attributes; falls back to a plain copy when links are unavailable.</summary>
    void CopyFile(string source, string destination, bool overwrite);

    bool TryCreateHardLink(string linkPath, string existingFile);

    /// <summary>Flushes to stable storage. Required before a manifest or commit can be trusted.</summary>
    void FlushToDisk(Stream stream);

    void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp);

    DateTimeOffset GetLastWriteTimeUtc(string path);

    /// <summary>
    /// Reads only as many bytes as are needed to resume a partial download.
    /// The resume path must not read 4 GB to find out how far it got.
    /// </summary>
    Task<long> GetContentLengthAsync(string url, CancellationToken cancellationToken);

    /// <summary>Base path for the file system (e.g., application data directory).</summary>
    string BasePath { get; }

    /// <summary>Reads all text from a file asynchronously.</summary>
    Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken);

    /// <summary>Writes text to a file asynchronously.</summary>
    Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken);
}

/// <summary>
/// Hashing, as a port. A stream-based API because a 4 GB mod is hashed while it
/// downloads, not in a second pass afterwards.
/// </summary>
public interface IHashService
{
    Task<string> ComputeSha512Async(Stream stream, CancellationToken cancellationToken);

    Task<string> ComputeSha1Async(Stream stream, CancellationToken cancellationToken);

    Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken);

    string ComputeSha512(string input);

    string ComputeSha256(string input);
}

/// <summary>
/// A cryptographic capability, so the Application layer can require signing and
/// verification without knowing whether the implementation is Ed25519, RSA or
/// whatever we migrate to later.
///
/// Signing takes the key as an argument on purpose. A parameterless
/// <c>Sign(data)</c> would have to invent a key, and a key that a component can
/// silently generate is a key that ends up in a log, in a repo, or in a signature
/// nobody can verify later.
/// </summary>
public interface ISignatureService
{
    byte[] Sign(ReadOnlySpan<byte> data, ReadOnlySpan<byte> privateKey);

    bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey);

    int PublicKeySize { get; }

    int PrivateKeySize { get; }
}

/// <summary>
/// Secrets at rest. Provider API keys are stored encrypted and are write-only over
/// the API: reading one back yields a fingerprint, never the value.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedValue);

    /// <summary>Short, non-reversible identifier safe to display and to log.</summary>
    string Fingerprint(string plaintext);

    bool IsProtected(string value);
}

/// <summary>
/// The signed message from the caller, used for audit records and rate-limit
/// bucketing. Never trust a client-supplied value for authorization decisions —
/// only for correlating them.
/// </summary>
public interface IRequestContext
{
    string? CorrelationId { get; }

    string? IpAddress { get; }

    string? UserAgent { get; }

    Guid? UserId { get; }
}
