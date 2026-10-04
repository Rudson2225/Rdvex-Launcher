using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace RedeNerd.Infrastructure.Options;

/// <summary>
/// How long a password is held, how long a session lives, how hard the lockout
/// escalates.
///
/// The numbers live here, not scattered through the auth handlers, because they
/// are one policy: lengthening access tokens without lengthening refresh
/// rotation, or loosening lockout without extending the audit window, is how an
/// auth system ends up weaker than the sum of its parts.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// Access token lifetime. Short by design: the refresh token is the long-lived
    /// credential, and a leaked access token stops working on its own within minutes.
    /// </summary>
    [Range(1, 1440)]
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>Absolute lifetime of a refresh token family, regardless of activity.</summary>
    [Range(1, 365)]
    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>
    /// How long a rotated-away token stays recognizable. Reuse is only detectable
    /// while the original is still on record, so this has to outlive the normal
    /// rotation interval or a stolen-then-used token would look like a first use.
    /// </summary>
    [Range(1, 30)]
    public int ReuseDetectionDays { get; set; } = 7;

    /// <summary>Password reset link lifetime. Short: the link is a bearer credential.</summary>
    [Range(1, 1440)]
    public int PasswordResetMinutes { get; set; } = 30;

    /// <summary>
    /// Failed logins tolerated before the first lockout. Five is the usual
    /// compromise: low enough to make guessing impractical, high enough that a
    /// fat-fingered user is not locked out of their own account.
    /// </summary>
    [Range(1, 20)]
    public int LockoutThreshold { get; set; } = 5;

    /// <summary>Base lockout duration. Grows with each subsequent failure.</summary>
    [Range(1, 1440)]
    public int LockoutMinutes { get; set; } = 5;

    /// <summary>Ceiling for the escalating lockout, so a user can always come back.</summary>
    [Range(1, 10080)]
    public int LockoutMaxMinutes { get; set; } = 60;

    /// <summary>Whether a lockout also blocks TOTP attempts, not just passwords.</summary>
    public bool LockoutAppliesToTwoFactor { get; set; } = true;

    /// <summary>Minimum accepted password length.</summary>
    [Range(8, 128)]
    public int MinimumPasswordLength { get; set; } = 12;

    /// <summary>How many recovery codes are issued when TOTP is enabled.</summary>
    [Range(4, 20)]
    public int RecoveryCodeCount { get; set; } = 10;

    /// <summary>TOTP time step. Six digits, 30 seconds — the interoperable default.</summary>
    [Range(1, 120)]
    public int TwoFactorStepSeconds { get; set; } = 30;

    /// <summary>
    /// Steps of clock drift tolerated either side of now. One step of slack absorbs
    /// ordinary phone clock drift; more would widen the window an attacker with a
    /// captured code has to replay it.
    /// </summary>
    [Range(0, 5)]
    public int TwoFactorWindowSteps { get; set; } = 1;

    /// <summary>
    /// Cross-field rules, as a <see cref="ValidateOptionsResult"/> rather than an
    /// exception so they run inside the options pipeline at startup and report every
    /// problem at once.
    /// </summary>
    public static ValidateOptionsResult Validate(AuthOptions options)
    {
        var failures = new List<string>();

        if (options.LockoutMaxMinutes < options.LockoutMinutes)
        {
            failures.Add(
                "LockoutMaxMinutes não pode ser menor que LockoutMinutes: a escalada de bloqueio ficaria sem efeito.");
        }

        if (options.ReuseDetectionDays > options.RefreshTokenDays)
        {
            failures.Add(
                "ReuseDetectionDays não pode ser maior que RefreshTokenDays: um token já expirado não poderia ser detectado como reuso.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// Signing material for access tokens.
///
/// Nothing here has a usable default. A key that ships in the repository is a key
/// that ships in every clone, so the API refuses to start without one — see
/// <c>JwtOptions.Validate</c> and ARCHITECTURE.md §11 control 7.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>Issuer claim. Identifies this deployment, and is validated on the way back in.</summary>
    public string Issuer { get; set; } = "redenerd-api";

    /// <summary>Audience claim. Identifies the client the token is for.</summary>
    public string Audience { get; set; } = "redenerd-client";

    /// <summary>HMAC-SHA256 signing key, at least 32 bytes. From env or user-secrets, never from appsettings.json.</summary>
    public string? SigningKey { get; set; }

    /// <summary>Key identifier, so a key can be rotated without invalidating every token at once.</summary>
    public string SigningKeyId { get; set; } = "v1";

    public static ValidateOptionsResult Validate(JwtOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            failures.Add(
                "Jwt:SigningKey ausente. Defina a variável de ambiente Jwt__SigningKey (ou user-secrets). " +
                "appsettings.json nunca guarda segredo (§11 controle 7).");
        }
        else if (System.Text.Encoding.UTF8.GetByteCount(options.SigningKey) < 32)
        {
            failures.Add("Jwt:SigningKey precisa ter ao menos 32 bytes para HS256.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Retry and health behaviour for the database connection.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>
    /// Transient failures — a failover, a dropped connection — are retried rather
    /// than surfaced to a player as a 500. 429 is never transient in this sense.
    /// </summary>
    [Range(0, 10)]
    public int MaxRetryCount { get; set; } = 3;

    [Range(1, 60)]
    public int CommandTimeoutSeconds { get; set; } = 15;

    /// <summary>Whether EF may log parameter values. Off in any environment with user data.</summary>
    public bool EnableSensitiveDataLogging { get; set; }
}

/// <summary>
/// Key material for the AES-GCM protection of provider API keys (§11 control 8).
/// Same rule as <see cref="JwtOptions"/>: absent means the API does not start.
/// </summary>
public sealed class SecretProtectionOptions
{
    public const string SectionName = "SecretProtection";

    /// <summary>Base64 32-byte key. From the secret store only.</summary>
    public string? MasterKey { get; set; }

    public static ValidateOptionsResult Validate(SecretProtectionOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.MasterKey))
        {
            failures.Add(
                "SecretProtection:MasterKey ausente. Sem ela, provider API keys não podem ser guardadas com segurança.");

            return ValidateOptionsResult.Fail(failures);
        }

        // The length has to be checked on what the base64 actually decodes to.
        // TryFromBase64String into a 32-byte buffer returns false both for a
        // malformed string and for a valid one that decodes to something longer,
        // so a wrong-length key would otherwise sail through.
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(options.MasterKey);
        }
        catch (FormatException)
        {
            failures.Add("SecretProtection:MasterKey não é base64 válido.");
            return ValidateOptionsResult.Fail(failures);
        }

        if (decoded.Length != 32)
        {
            failures.Add(
                $"SecretProtection:MasterKey precisa ter exatamente 32 bytes em base64 (chave AES-256); esta tem {decoded.Length}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
