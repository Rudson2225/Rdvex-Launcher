using System.Security.Cryptography;

namespace RedeNerd.Domain.Modpacks;

public enum HashAlgorithmKind
{
    Unknown = 0,
    Sha512 = 1,
    Sha256 = 2,
    Sha1 = 3,
    Md5 = 4,
}

/// <summary>
/// The strongest digest we hold for a file, in the provider's own words.
///
/// <see cref="IsAuthoritative"/> is the field that matters operationally: a hash a
/// provider supplied is an assertion we can check a download against, while a hash
/// we computed ourselves only proves the file has not changed <em>since we saw
/// it</em>. Repair logic must not confuse the two.
/// </summary>
public sealed record FileHash
{
    private FileHash(HashAlgorithmKind algorithm, string value, bool isAuthoritative)
    {
        Algorithm = algorithm;
        Value = value;
        IsAuthoritative = isAuthoritative;
    }

    public HashAlgorithmKind Algorithm { get; }

    /// <summary>Lower-case hex digest.</summary>
    public string Value { get; }

    /// <summary>True when the provider asserted this digest, false when we computed it.</summary>
    public bool IsAuthoritative { get; }

    /// <summary>
    /// SHA-512 &gt; SHA-256 &gt; SHA-1 &gt; MD5. Unknown sorts last so an unrecognised
    /// algorithm can never win a comparison and quietly become the integrity check.
    /// </summary>
    public int Strength => Algorithm switch
    {
        HashAlgorithmKind.Sha512 => 4,
        HashAlgorithmKind.Sha256 => 3,
        HashAlgorithmKind.Sha1 => 2,
        HashAlgorithmKind.Md5 => 1,
        _ => 0,
    };

    public static FileHash FromProvider(HashAlgorithmKind algorithm, string value) =>
        Create(algorithm, value, isAuthoritative: true);

    public static FileHash Computed(HashAlgorithmKind algorithm, string value) =>
        Create(algorithm, value, isAuthoritative: false);

    public static FileHash Create(HashAlgorithmKind algorithm, string value, bool isAuthoritative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var normalized = Normalize(value, algorithm);

        // An unrecognised algorithm carries no integrity meaning, so there is
        // nothing to validate it against. Rejecting it here would turn a provider
        // that adds a fifth algorithm into a hard failure instead of a
        // "cannot be verified" state that the installer already knows how to handle.
        if (ExpectedHexLength(algorithm) > 0 && normalized.Length != ExpectedHexLength(algorithm))
        {
            throw new FormatException(
                $"Digest de {algorithm} deve ter {ExpectedHexLength(algorithm)} caracteres hexadecimais, recebido {normalized.Length}.");
        }

        return new FileHash(algorithm, normalized, isAuthoritative);
    }

    public static bool TryCreate(HashAlgorithmKind algorithm, string? value, bool isAuthoritative, out FileHash? hash)
    {
        hash = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            hash = Create(algorithm, value, isAuthoritative);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static FileHash Sha512FromProvider(string value) => FromProvider(HashAlgorithmKind.Sha512, value);

    public static FileHash Sha1FromProvider(string value) => FromProvider(HashAlgorithmKind.Sha1, value);

    public static int ExpectedHexLength(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Sha512 => 128,
        HashAlgorithmKind.Sha256 => 64,
        HashAlgorithmKind.Sha1 => 40,
        HashAlgorithmKind.Md5 => 32,
        _ => 0,
    };

    /// <summary>
    /// Providers are inconsistent about case, whitespace and <c>0x</c> prefixes.
    /// Normalising here means the comparison below is a plain ordinal compare.
    /// </summary>
    private static string Normalize(string value, HashAlgorithmKind algorithm)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[2..];
        }

        if (ExpectedHexLength(algorithm) > 0 &&
            !trimmed.All(static c => char.IsAsciiHexDigit(c)))
        {
            throw new FormatException($"Digest de {algorithm} contém caracteres não hexadecimais.");
        }

        return trimmed.ToLowerInvariant();
    }

    /// <summary>Constant-time comparison; digests are compared on a hot path.</summary>
    public bool Matches(string candidateValue)
    {
        try
        {
            var candidate = Normalize(candidateValue, Algorithm);
            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(Value),
                System.Text.Encoding.ASCII.GetBytes(candidate));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public override string ToString() => $"{Algorithm}:{Value[..Math.Min(12, Value.Length)]}…";
}
