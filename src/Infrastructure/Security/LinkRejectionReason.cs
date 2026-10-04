using System.Net;
using System.Net.Sockets;
using RedeNerd.Domain.Community;

namespace RedeNerd.Infrastructure.Security;

public enum LinkRejectionReason
{
    None = 0,
    Malformed = 1,
    NotAbsolute = 2,
    SchemeNotHttps = 3,
    SchemeForbidden = 4,
    MissingHost = 5,
    HostNotPublic = 6,
    UserInfoPresent = 7,
    TooLong = 8,
}

public sealed record LinkValidationResult(bool IsValid, LinkRejectionReason Reason, string? Message)
{
    public static LinkValidationResult Valid { get; } = new(true, LinkRejectionReason.None, null);

    public static LinkValidationResult Invalid(LinkRejectionReason reason, string message) => new(false, reason, message);
}

/// <summary>
/// Decides whether a community link is safe to show and safe to open.
///
/// Applied on write (so a bad link is rejected with a useful message) *and* on
/// read (so a row that reached the database another way still cannot put a
/// <c>javascript:</c> or <c>data:</c> URL in front of a player). Validating only on
/// write would mean trusting every future code path that can touch the row.
///
/// The rules, in order:
///   1. HTTPS only. HTTP is rejected rather than upgraded: an admin who typed
///      <c>http://</c> made a mistake worth surfacing.
///   2. No user-info (<c>https://user:pass@host</c>) — it leaks credentials into
///      logs and referrers.
///   3. Host must be a public routable name or address. <c>localhost</c> and
///      <c>169.254.169.254</c> are refused: a "Discord invite" that points at the
///      machine running the panel is a targeting aid, not a link.
///   4. Length cap, to keep a URL from being used as a payload.
/// </summary>
public static class CommunityLinkPolicy
{
    public const int MaxUrlLength = 2048;

    private const string HttpsScheme = "https";

    public static LinkValidationResult Validate(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return LinkValidationResult.Invalid(LinkRejectionReason.Malformed, "Informe um endereço.");
        }

        if (url.Length > MaxUrlLength)
        {
            return LinkValidationResult.Invalid(LinkRejectionReason.TooLong, "Endereço muito longo.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return LinkValidationResult.Invalid(LinkRejectionReason.Malformed, "Endereço inválido.");
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            return LinkValidationResult.Invalid(LinkRejectionReason.MissingHost, "Endereço sem domínio.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return LinkValidationResult.Invalid(LinkRejectionReason.UserInfoPresent, "Remova usuário e senha do endereço.");
        }

        // Checked before the HTTPS test so the message names the real problem:
        // "use javascript:" is more actionable than "scheme not https".
        if (IsForbiddenScheme(uri.Scheme))
        {
            return LinkValidationResult.Invalid(
                LinkRejectionReason.SchemeForbidden,
                $"O esquema '{uri.Scheme}' não é permitido.");
        }

        if (!string.Equals(uri.Scheme, HttpsScheme, StringComparison.OrdinalIgnoreCase))
        {
            return LinkValidationResult.Invalid(
                LinkRejectionReason.SchemeNotHttps,
                "Use um endereço começando com https://.");
        }

        if (!IsPublicHost(uri))
        {
            return LinkValidationResult.Invalid(
                LinkRejectionReason.HostNotPublic,
                "O endereço precisa apontar para um domínio público.");
        }

        return LinkValidationResult.Valid;
    }

    /// <summary>
    /// Read-side guard. Returns null when the link must not be shown at all, so a
    /// compromised or corrupted row degrades to "no link" instead of "dangerous link".
    /// </summary>
    public static CommunityLink? Sanitize(CommunityLink link)
    {
        ArgumentNullException.ThrowIfNull(link);

        return Validate(link.Url?.ToString()).IsValid ? link : null;
    }

    private static bool IsForbiddenScheme(string scheme) =>
        scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("data", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("vbscript", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("file", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("blob", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("ftp", StringComparison.OrdinalIgnoreCase);

    private static bool IsPublicHost(Uri uri)
    {
        if (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // .local / .internal / bare hostnames resolve inside a network, not the public internet.
        if (!uri.Host.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        if (uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(uri.Host, out var address))
        {
            return IsPublicAddress(address);
        }

        return true;
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
        {
            return false;
        }

        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            // 0.0.0.0/8, 10/8, 100.64/10 (CGNAT), 127/8, 169.254/16, 172.16/12, 192.168/16, 224/4
            return bytes[0] switch
            {
                0 or 10 or 127 => false,
                100 => bytes[1] is >= 64 and <= 127,
                169 => bytes[1] == 254,
                172 => bytes[1] is >= 16 and <= 31,
                192 => bytes[1] == 168,
                >= 224 => false,
                _ => true,
            };
        }

        // Unique local addresses (fc00::/7) and unspecified.
        return bytes[0] != 0xFC && bytes[0] != 0xFD && !address.Equals(IPAddress.IPv6Any);
    }
}
