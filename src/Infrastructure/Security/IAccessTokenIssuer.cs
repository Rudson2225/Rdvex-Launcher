using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.Extensions.Options;
using RedeNerd.Infrastructure.Options;

namespace RedeNerd.Infrastructure.Security;

/// <summary>
/// Mints and validates access tokens, and mints refresh tokens.
///
/// The two credentials are deliberately different in kind. The access token is a
/// self-contained signed assertion that anyone holding it can read and verify —
/// which is what lets the API validate it without a database round-trip, and also
/// why it is short-lived and holds no authority of its own beyond "this user,
/// this role". The refresh token is an opaque 256-bit random string; the server
/// stores only its hash, so reading the database yields nothing usable.
/// </summary>
public interface IAccessTokenIssuer
{
    AccessToken Issue(Guid userId, string userName, string role, int securityStamp, DateTimeOffset now);

    /// <summary>Extracts the stamp the token was minted with, for reuse detection.</summary>
    bool TryReadSecurityStamp(string token, out int securityStamp);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt, int ExpiresInSeconds);

public sealed class AccessTokenIssuer(IOptions<JwtOptions> jwtOptions, IOptions<AuthOptions> authOptions) : IAccessTokenIssuer
{
    private readonly JwtOptions _jwt = jwtOptions.Value;
    private readonly AuthOptions _auth = authOptions.Value;
    private readonly JwtSecurityTokenHandler _handler = new();

    public AccessToken Issue(Guid userId, string userName, string role, int securityStamp, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(_jwt.SigningKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);

        var expiresAt = now.AddMinutes(_auth.AccessTokenMinutes);
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [JwtClaimNames.Subject] = userId.ToString(),
            [JwtClaimNames.UserName] = userName,
            [JwtClaimNames.Role] = role,
            [JwtClaimNames.SecurityStamp] = securityStamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [JwtClaimNames.IssuedAt] = now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey)),
            SecurityAlgorithms.HmacSha256);

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            Subject = new ClaimsIdentity(claims.Select(static c => new Claim(c.Key, c.Value?.ToString() ?? string.Empty))),
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = credentials,
        });

        return new AccessToken(
            _handler.WriteToken(token),
            expiresAt,
            (int)Math.Max(0, (expiresAt - now).TotalSeconds));
    }

    public bool TryReadSecurityStamp(string token, out int securityStamp)
    {
        securityStamp = 0;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            var principal = _handler.ValidateToken(
                token,
                new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = _jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = _jwt.Audience,
                    ValidateLifetime = false,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey ?? string.Empty)),
                },
                out var validated);

            var raw = principal.FindFirst(JwtClaimNames.SecurityStamp)?.Value;
            return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out securityStamp);
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException)
        {
            return false;
        }
    }
}

/// <summary>
/// Issues refresh tokens and the hash they are stored as.
///
/// The token itself is never persisted. What goes in the database is
/// SHA-256(token): a dump of the table is not a set of credentials, and an
/// attacker who does get a token through some other route still has to defeat the
/// rotation and reuse detection to use it for more than one request.
/// </summary>
public interface IRefreshTokenIssuer
{
    (string Token, string TokenHash) Issue(DateTimeOffset now);

    string Hash(string token);
}

public sealed class RefreshTokenIssuer(IOptions<AuthOptions> authOptions) : IRefreshTokenIssuer
{
    private const int TokenSizeInBytes = 32;

    private readonly AuthOptions _auth = authOptions.Value;

    public (string Token, string TokenHash) Issue(DateTimeOffset now)
    {
        var token = Base64UrlEncode(RandomNumberGenerator.GetBytes(TokenSizeInBytes));
        _ = now;
        return (token, Hash(token));
    }

    public string Hash(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    internal static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// How long a lockout lasts after the Nth consecutive failure.
///
/// Escalating rather than fixed, because a fixed delay makes an offline guessing
/// attack only marginally slower: the attacker simply waits it out. Doubling
/// turns N attempts from N minutes of work into exponentially more, and the
/// ceiling guarantees the user can always get back in — an account nobody can
/// ever unlock is a support burden, not security.
/// </summary>
public interface ILockoutPolicy
{
    TimeSpan DurationFor(int consecutiveFailures, DateTimeOffset now);
}

public sealed class LockoutPolicy(IOptions<AuthOptions> authOptions) : ILockoutPolicy
{
    private readonly AuthOptions _auth = authOptions.Value;

    public TimeSpan DurationFor(int consecutiveFailures, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(consecutiveFailures);
        _ = now;

        if (consecutiveFailures < _auth.LockoutThreshold)
        {
            return TimeSpan.Zero;
        }

        // Each failure past the threshold doubles the wait, capped.
        var stepsPast = consecutiveFailures - _auth.LockoutThreshold;
        var exponent = Math.Min(stepsPast, 16);
        var minutes = Math.Min(_auth.LockoutMinutes * Math.Pow(2, exponent), _auth.LockoutMaxMinutes);

        return TimeSpan.FromMinutes(minutes);
    }
}

/// <summary>Claim names, in one place so issuer and validator cannot drift apart.</summary>
public static class JwtClaimNames
{
    public const string Subject = "sub";
    public const string UserName = "unique_name";
    public const string Role = "role";
    public const string SecurityStamp = "rn_stamp";
    public const string IssuedAt = "iat";
}
