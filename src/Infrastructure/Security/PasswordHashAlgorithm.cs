using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.Security;

public enum PasswordHashAlgorithm
{
    Argon2id = 0,
    Pbkdf2Sha256 = 1,
}

public sealed record PasswordHashResult(
    string Algorithm,
    string Salt,
    string Hash,
    int MemoryKilobytes,
    int Iterations,
    int DegreeOfParallelism);

/// <summary>
/// Password hashing. Never plain text, never a fast hash.
///
/// Argon2id is the default. .NET ships no Argon2, so a managed implementation is
/// used rather than a P/Invoke: the launcher targets Windows, Linux and Android,
/// and a managed implementation has no per-RID native dependency to get wrong.
/// The memory cost of Argon2 is the point — it is what makes GPU cracking
/// expensive — so the parameters are recorded per hash and re-validated on verify
/// instead of being read from current config at login time. That way raising the
/// cost later does not lock existing users out.
/// </summary>
public sealed class PasswordHasher : IPasswordHasher
{
    /// <summary>
    /// OWASP-aligned Argon2id baseline. Deliberately not at the very edge: this
    /// runs on a player's machine during login, and a configuration that makes the
    /// launcher feel broken gets worked around by users choosing weaker passwords.
    /// </summary>
    public const int DefaultMemoryKilobytes = 19 * 1024;

    public const int DefaultIterations = 2;
    public const int DefaultDegreeOfParallelism = 1;

    private const int SaltSize = 16;
    private const int HashSize = 32;

    public string Hash(string password, out PasswordHashResult result)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        result = new PasswordHashResult(
            nameof(PasswordHashAlgorithm.Argon2id),
            Convert.ToBase64String(salt),
            string.Empty,
            DefaultMemoryKilobytes,
            DefaultIterations,
            DefaultDegreeOfParallelism);

        var hash = DeriveArgon2id(password, salt, result);
        result = result with { Hash = Convert.ToBase64String(hash) };

        return Serialize(result);
    }

    public bool Verify(string password, string serialized)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(serialized))
        {
            return false;
        }

        PasswordHashResult? parsed;
        try
        {
            parsed = Deserialize(serialized);
        }
        catch (FormatException)
        {
            return false;
        }

        if (parsed is null)
        {
            return false;
        }

        var salt = Convert.FromBase64String(parsed.Salt);
        var expected = Convert.FromBase64String(parsed.Hash);

        var actual = parsed.Algorithm == nameof(PasswordHashAlgorithm.Pbkdf2Sha256)
            ? Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                parsed.Iterations,
                HashAlgorithmName.SHA256,
                expected.Length)
            : DeriveArgon2id(password, salt, parsed);

        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>
    /// True when the stored hash uses weaker parameters than current policy, meaning
    /// the user should be re-hashed on their next successful login.
    /// </summary>
    public bool NeedsRehash(string serialized)
    {
        try
        {
            var parsed = Deserialize(serialized);
            return parsed is null
                || parsed.Algorithm != nameof(PasswordHashAlgorithm.Argon2id)
                || parsed.MemoryKilobytes < DefaultMemoryKilobytes
                || parsed.Iterations < DefaultIterations;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    private static byte[] DeriveArgon2id(string password, byte[] salt, PasswordHashResult parameters)
    {
        using var argon2 = new Argon2id(
            Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            DegreeOfParallelism = parameters.DegreeOfParallelism,
            Iterations = parameters.Iterations,
            MemorySize = parameters.MemoryKilobytes,
        };

        return argon2.GetBytes(HashSize);
    }

    private static string Serialize(PasswordHashResult result) => string.Join(
        '$',
        result.Algorithm,
        result.MemoryKilobytes.ToString(CultureInfo.InvariantCulture),
        result.Iterations.ToString(CultureInfo.InvariantCulture),
        result.DegreeOfParallelism.ToString(CultureInfo.InvariantCulture),
        result.Salt,
        result.Hash);

    private static PasswordHashResult? Deserialize(string serialized)
    {
        var parts = serialized.Split('$', StringSplitOptions.None);
        if (parts.Length != 6)
        {
            return null;
        }

        return new PasswordHashResult(
            parts[0],
            parts[4],
            parts[5],
            int.Parse(parts[1], CultureInfo.InvariantCulture),
            int.Parse(parts[2], CultureInfo.InvariantCulture),
            int.Parse(parts[3], CultureInfo.InvariantCulture));
    }
}

public interface IPasswordHasher
{
    string Hash(string password, out PasswordHashResult result);

    bool Verify(string password, string serialized);

    bool NeedsRehash(string serialized);
}
