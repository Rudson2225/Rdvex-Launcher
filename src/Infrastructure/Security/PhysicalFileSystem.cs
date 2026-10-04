using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.Security;

/// <summary>
/// The public half of the file system, plus the two operations that cannot be
/// expressed portably and would otherwise be re-implemented (slightly wrongly) at
/// every call site: atomic-ish directory replacement and link counts.
/// </summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan));

    public Stream OpenRead(string path) => new FileStream(
        path,
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read,
        bufferSize: 64 * 1024,
        FileOptions.SequentialScan);

    public Task<Stream> OpenWriteAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(CreateWriteStream(path));

    public Stream OpenWrite(string path) => CreateWriteStream(path);

    /// <summary>
    /// Write-through with an explicit buffer. Sequential write mode matters: a 4 GB
    /// mod downloaded without it can be slower than the network.
    /// </summary>
    private static FileStream CreateWriteStream(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        return new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
        Directory.Exists(path)
            ? Directory.EnumerateFiles(path, searchPattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList()
            : [];

    public IReadOnlyList<string> EnumerateDirectories(string path) =>
        Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : [];

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteDirectory(string path, bool recursive)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive);
        }
    }

    public void MoveFile(string source, string destination, bool overwrite) =>
        File.Move(source, destination, overwrite);

    public void MoveDirectory(string source, string destination) =>
        Directory.Move(source, destination);

    public void CopyFile(string source, string destination, bool overwrite)
    {
        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.Copy(source, destination, overwrite);
    }

    /// <summary>
    /// Hard-linking from the content-addressed cache avoids duplicating multi-GB
    /// payloads per instance. .NET has no managed API for this, so it is a thin
    /// P/Invoke: <c>link(2)</c> on Unix, <c>CreateHardLinkW</c> on Windows.
    ///
    /// Every failure path returns false and the caller copies instead. That is not
    /// an optimisation detail — Android's scoped storage, FAT/exFAT SD cards and
    /// cross-device cache/instance layouts all legitimately refuse links, and a
    /// launcher's install must still succeed on those.
    /// </summary>
    public bool TryCreateHardLink(string linkPath, string existingFile)
    {
        if (!File.Exists(existingFile))
        {
            return false;
        }

        try
        {
            var parent = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            if (File.Exists(linkPath))
            {
                File.Delete(linkPath);
            }

            return HardLink.TryCreate(linkPath, existingFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public void FlushToDisk(Stream stream)
    {
        if (stream is FileStream fileStream)
        {
            fileStream.Flush(flushToDisk: true);
        }
        else
        {
            stream.Flush();
        }
    }

    public void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp) =>
        File.SetLastWriteTimeUtc(path, timestamp.UtcDateTime);

    public DateTimeOffset GetLastWriteTimeUtc(string path) =>
        new(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

    public async Task<long> GetContentLengthAsync(string url, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        return response.Content.Headers.ContentLength ?? 0;
    }

    public string BasePath => Directory.GetCurrentDirectory();

    public async Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken)
    {
        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, contents, cancellationToken).ConfigureAwait(false);
    }
}

public sealed class HashingService : IHashService
{
    public async Task<string> ComputeSha512Async(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await SHA512.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    public async Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    // SHA-1 is weak on its own and is never used as the primary integrity check.
    // It is computed only to *compare against* a SHA-1 that CurseForge published
    // (fileHashes[1]), so that an already-published file can be verified at all.
    // Verification still prefers SHA-512 whenever the provider supplies it.
#pragma warning disable CA5350
    public async Task<string> ComputeSha1Async(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }
#pragma warning restore CA5350

    public string ComputeSha512(string input)
    {
        var hash = SHA512.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(hash);
    }

    public string ComputeSha256(string input)
    {
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(hash);
    }
}

/// <summary>
/// Canonical JSON-ish serialisation used for manifest hashing and signatures.
///
/// Determinism is the requirement: the same logical manifest must produce
/// byte-identical output on any machine, or a signature computed at publish time
/// will not verify at install time. Properties are emitted in a fixed order with
/// invariant formatting and no insignificant whitespace.
/// </summary>
public static class CanonicalSerializer
{
    public static string Serialize(object value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var builder = new StringBuilder(4096);
        Write(builder, value);
        return builder.ToString();
    }

    public static byte[] SerializeToUtf8(object value) => Encoding.UTF8.GetBytes(Serialize(value));

    public static string ComputeSha512Hex(object value) =>
        Convert.ToHexStringLower(SHA512.HashData(SerializeToUtf8(value)));

    private static void Write(StringBuilder builder, object? value)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                return;

            case string s:
                WriteString(builder, s);
                return;

            case bool b:
                builder.Append(b ? "true" : "false");
                return;

            case byte[] bytes:
                builder.Append('"').Append(Convert.ToBase64String(bytes)).Append('"');
                return;

            case IFormattable formattable when value.GetType().IsPrimitive
                || value is decimal
                || value is DateTimeOffset
                || value is TimeSpan
                || value is int or long or short or byte or double or float or uint or ulong or ushort or sbyte:
                builder.Append(formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                return;

            case System.Collections.IDictionary dictionary:
                WriteDictionary(builder, dictionary);
                return;

            case System.Collections.IEnumerable enumerable:
                WriteEnumerable(builder, enumerable);
                return;

            default:
                WriteObject(builder, value);
                return;
        }
    }

    private static void WriteDictionary(StringBuilder builder, System.Collections.IDictionary dictionary)
    {
        // Sorted by key: a dictionary's enumeration order is an implementation detail.
        var keys = dictionary.Keys.Cast<object>()
            .Select(k => k?.ToString() ?? string.Empty)
            .OrderBy(static k => k, StringComparer.Ordinal)
            .ToList();

        builder.Append('{');
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            WriteString(builder, keys[i]);
            builder.Append(':');
            Write(builder, dictionary[keys[i]]);
        }

        builder.Append('}');
    }

    private static void WriteEnumerable(StringBuilder builder, System.Collections.IEnumerable enumerable)
    {
        builder.Append('[');
        var first = true;
        foreach (var item in enumerable)
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            Write(builder, item);
        }

        builder.Append(']');
    }

    private static void WriteObject(StringBuilder builder, object value)
    {
        var properties = value
            .GetType()
            .GetProperties()
            .Where(static p => p.CanRead && p.GetIndexParameters().Length == 0)
            .OrderBy(static p => p.Name, StringComparer.Ordinal)
            .ToList();

        builder.Append('{');
        for (var i = 0; i < properties.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            WriteString(builder, properties[i].Name);
            builder.Append(':');
            Write(builder, properties[i].GetValue(value));
        }

        builder.Append('}');
    }

    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (char.IsControl(c))
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}

public static class PathSafety
{
    /// <summary>
    /// Rejects any path that would escape its extraction root.
    ///
    /// Archive entries are attacker-controlled strings. `../`, an absolute path, a
    /// drive-qualified path, and a UNC path are all ways to write outside the
    /// directory we thought we were writing into, so they are refused outright
    /// rather than sanitised — there is no legitimate modpack file that needs them.
    /// </summary>
    public static bool IsSafeRelativePath([NotNullWhen(true)] string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('\\', '/').Trim();

        if (normalized.StartsWith('/') || normalized.StartsWith("~/", StringComparison.Ordinal))
        {
            return false;
        }

        if (normalized.Length >= 2 && normalized[1] == ':')
        {
            return false;
        }

        if (normalized.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                return false;
            }
        }

        return normalized.Length > 0;
    }

    /// <summary>Resolves <paramref name="relativePath"/> under <paramref name="root"/>, refusing escapes.</summary>
    public static string? ResolveWithin(string root, string relativePath)
    {
        if (!IsSafeRelativePath(relativePath))
        {
            return null;
        }

        var fullRoot = Path.GetFullPath(root);
        var combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        // Defence in depth: the segment check above should already guarantee this,
        // but "already guaranteed by a string check" is exactly the kind of claim
        // that breaks after a refactor.
        if (!combined.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !string.Equals(combined, fullRoot, StringComparison.Ordinal))
        {
            return null;
        }

        return combined;
    }
}
