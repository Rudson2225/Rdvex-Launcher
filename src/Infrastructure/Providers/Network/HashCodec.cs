using System.Text.Json;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.Providers.Network;

/// <summary>
/// The jsonb representation of a file's digests, as stored in
/// <c>modpack_files.hashes</c>: <c>[{algorithm, value, authoritative}]</c>.
///
/// A list rather than columns, because providers publish different algorithms and the
/// verification policy picks the strongest one present. Authoritative-ness is stored
/// rather than assumed: a digest this network computed is not the same claim as one a
/// provider asserted, and the installer has to be able to tell them apart after a
/// round trip through the database.
/// </summary>
internal static class HashCodec
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<FileHash> Decode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        List<StoredHash>? stored;
        try
        {
            stored = JsonSerializer.Deserialize<List<StoredHash>>(json, Options);
        }
        catch (JsonException)
        {
            // A row written by an older build, or by hand, must not take down a search
            // for every other pack. An unreadable digest list degrades to "no hashes",
            // which the download plan reports as Warn rather than Enforce.
            return [];
        }

        if (stored is null)
        {
            return [];
        }

        var hashes = new List<FileHash>(stored.Count);
        foreach (var item in stored)
        {
            if (Parse(item.Algorithm) is { } algorithm &&
                FileHash.TryCreate(algorithm, item.Value, item.Authoritative, out var hash) &&
                hash is not null)
            {
                hashes.Add(hash);
            }
        }

        return hashes;
    }

    public static string Encode(IEnumerable<FileHash> hashes) => JsonSerializer.Serialize(
        hashes.Select(h => new StoredHash
        {
            Algorithm = h.Algorithm.ToString(),
            Value = h.Value,
            Authoritative = h.IsAuthoritative,
        }),
        Options);

    /// <summary>
    /// An algorithm this build does not know is not an error: the digest is dropped
    /// (the installer then reports the file as unverifiable) rather than guessed at.
    /// </summary>
    private static HashAlgorithmKind? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "sha512" => HashAlgorithmKind.Sha512,
        "sha256" => HashAlgorithmKind.Sha256,
        "sha1" => HashAlgorithmKind.Sha1,
        "md5" => HashAlgorithmKind.Md5,
        _ => null,
    };

    private sealed class StoredHash
    {
        public string? Algorithm { get; set; }

        public string? Value { get; set; }

        public bool Authoritative { get; set; }
    }
}
