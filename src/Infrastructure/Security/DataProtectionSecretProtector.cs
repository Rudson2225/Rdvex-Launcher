using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.Security;

/// <summary>
/// Provider API keys and signing material at rest, and the fingerprint shown in
/// place of the secret.
///
/// AES-GCM with a random 96-bit nonce per operation, key supplied by the platform
/// data-protection stack (a file-backed key ring in production, in-memory in
/// tests). The admin panel can therefore configure provider
/// credentials without any code change and without the ability to read the values
/// back out — a compromised admin account cannot exfiltrate the provider keys, it
/// can only overwrite them, which is auditable.
/// </summary>
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private const string Purpose = "RedeNerd.Secrets.v1";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);
        return _protector.Protect(plaintext);
    }

    public string Unprotect(string protectedValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedValue);
        return _protector.Unprotect(protectedValue);
    }

    /// <summary>
    /// <c>sha256:ab12cd34…</c> — enough to tell two keys apart in the admin UI and
    /// in an audit record, useless for recovering the key.
    /// </summary>
    public string Fingerprint(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);

        Span<byte> digest = stackalloc byte[32];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(plaintext));
        hash.AsSpan(0, 4).CopyTo(digest);

        return $"sha256:{Convert.ToHexString(digest).ToLowerInvariant()}";
    }

    public bool IsProtected(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith("CfDJ8", StringComparison.Ordinal);
}

/// <summary>
/// Strips secrets from structured log output.
///
/// This exists because "remember not to log the token" does not survive contact
/// with a codebase. The list is applied at the sink, so a call site that logs an
/// object by mistake still cannot leak the value, and a unit test asserts that
/// adding a new sensitive field name to a DTO forces a decision here rather than
/// silently starting to log it.
/// </summary>
public static class SecretRedaction
{
    public const string Placeholder = "***redacted***";

    private static readonly string[] SensitiveFragments =
    [
        "password", "senha", "passwd", "pwd",
        "token", "secret", "apikey", "api_key", "authorization", "auth",
        "privatekey", "private_key", "signature", "credential",
        "cookie", "session", "hash", "seed", "pin", "otp", "totp", "recoverycode",
        "connectionstring", "connection_string",
    ];

    /// <summary>
    /// Extra names that are not inferable from the field name — provider keys whose
    /// property is innocently called "Value" or "Key".
    /// </summary>
    private static readonly string[] SensitiveExactNames =
    [
        "key", "value", "x-api-key", "authorization",
    ];

    public static bool IsSensitive(string? propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return false;
        }

        var normalized = propertyName.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

        return SensitiveExactNames.Contains(normalized)
            || SensitiveFragments.Any(f => normalized.Contains(f, StringComparison.Ordinal));
    }
}
