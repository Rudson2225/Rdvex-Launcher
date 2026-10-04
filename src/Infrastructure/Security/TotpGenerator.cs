using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace RedeNerd.Infrastructure.Security;

/// <summary>
/// RFC 6238 time-based one-time passwords, and RFC 3548 Base32 for the shared
/// secret.
///
/// Implemented here rather than pulled from a package so the algorithm is
/// verifiable against the RFC test vectors in the unit suite — a 2FA implementation
/// that is subtly wrong fails closed and locks every user out of their own account,
/// which is the worst possible failure mode for a login path.
///
/// Deliberately SHA-1 and six digits: that is what authenticator apps implement.
/// It is not a password hash and does not need to be, because the code is used
/// once and expires in <see cref="AuthOptions.TwoFactorStepSeconds"/> seconds.
/// </summary>
public sealed class TotpGenerator
{
    public const int DefaultDigits = 6;

    public const int DefaultPeriodSeconds = 30;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>Generates a new shared secret, in Base32, for showing as a QR enrolment URI.</summary>
    public static string CreateSecret(int byteLength = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(byteLength, 10);

        return ToBase32(RandomNumberGenerator.GetBytes(byteLength));
    }

    /// <summary>Computes the code for a given counter step. Pure; the clock is the caller's.</summary>
    // CA5350: HMAC-SHA1 is required here, not a legacy leftover. RFC 6238 TOTP is
    // defined over HMAC-SHA1 and every authenticator app implements exactly that;
    // SHA-256 TOTP would produce codes no phone accepts. This is not a password
    // hash — the output is used once and expires within a 30-second step.
    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 6238 mandates HMAC-SHA1 for TOTP interop with authenticator apps. Not a password hash.")]
    public static string ComputeCode(string base32Secret, long timeStep, int digits = DefaultDigits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base32Secret);
        ArgumentOutOfRangeException.ThrowIfLessThan(digits, 6);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(digits, 8);

        var counter = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, timeStep);

        using var hmac = new HMACSHA1(FromBase32(base32Secret));
        var hash = hmac.ComputeHash(counter);

        // RFC 4226 dynamic truncation: the low nibble of the last byte says which
        // four bytes of the hash are the code.
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
            | (hash[offset + 1] << 16)
            | (hash[offset + 2] << 8)
            | hash[offset + 3];

        var modulus = (int)Math.Pow(10, digits);
        return (binary % modulus).ToString($"D{digits}", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The step number for an instant. Pure arithmetic on the clock's timestamp.</summary>
    public static long TimeStepFor(DateTimeOffset instant, int stepSeconds) =>
        instant.ToUnixTimeSeconds() / stepSeconds;

    /// <summary>
    /// Constant-time comparison. A login path that leaks how many leading digits
    /// were right is a login path that can be brute-forced digit by digit.
    /// </summary>
    public static bool VerifyCode(string base32Secret, string? code, long timeStep, int digits = DefaultDigits)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var candidate = code.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (candidate.Length != digits || !candidate.All(char.IsAsciiDigit))
        {
            return false;
        }

        var expected = ComputeCode(base32Secret, timeStep, digits);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(candidate));
    }

    /// <summary>
    /// The otpauth:// URI that authenticator apps consume. Built here so every
    /// enrolment flow produces the same, well-formed URI.
    /// </summary>
    /// <summary>
    /// The otpauth:// URI an authenticator app scans.
    ///
    /// The step is a parameter rather than a constant because the server that
    /// verifies the code reads the step from configuration. If the URI advertised
    /// 30 while the server expected 60, the app would show a code the server then
    /// rejected — and the user would have no way to tell which side was wrong.
    /// </summary>
    public static string BuildEnrolmentUri(
        string issuer,
        string accountName,
        string base32Secret,
        int digits = DefaultDigits,
        int periodSeconds = DefaultPeriodSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        ArgumentOutOfRangeException.ThrowIfLessThan(periodSeconds, 1);


        var label = Uri.EscapeDataString($"{issuer}:{accountName}");
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["secret"] = base32Secret,
            ["issuer"] = issuer,
            ["algorithm"] = "SHA1",
            ["digits"] = digits.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["period"] = periodSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        var query = string.Join('&', parameters.Select(static p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        return $"otpauth://totp/{label}?{query}";
    }

    internal static string ToBase32(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder((data.Length * 8 / 5) + 1);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                builder.Append(Base32Alphabet[(buffer >> (bitsLeft - 5)) & 0x1F]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
        {
            builder.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }

        return builder.ToString();
    }

    internal static byte[] FromBase32(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var normalized = value.Trim().TrimEnd('=').Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        var output = new byte[normalized.Length * 5 / 8];
        var outputIndex = 0;
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var c in normalized)
        {
            var index = Base32Alphabet.IndexOf(c);
            if (index < 0)
            {
                throw new FormatException($"Caractere inválido em segredo Base32: '{c}'.");
            }

            buffer = (buffer << 5) | index;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                output[outputIndex++] = (byte)(buffer >> (bitsLeft - 8));
                bitsLeft -= 8;
            }
        }

        return output;
    }
}
