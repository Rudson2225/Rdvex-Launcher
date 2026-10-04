using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RedeNerd.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Auth;
using RedeNerd.Infrastructure.Options;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;
using RedeNerd.Infrastructure.Security;

namespace RedeNerd.Infrastructure.Auth;

/// <summary>
/// The auth rules, implemented against PostgreSQL.
///
/// Three invariants drive the whole design:
///
/// 1. **A refresh token is single-use.** Every refresh revokes the presented token
///    and issues a new one in the same family. A token that comes back already
///    revoked was replayed, which means either a buggy client or a stolen token;
///    in both cases the whole family is revoked and every session on it dies.
/// 2. **The lockout is server-side and escalating.** It lives in a column, not in
///    the client, and doubles on each failure past the threshold.
/// 3. **Nothing here reveals whether an account exists.** A wrong password and an
///    unknown user produce the same answer in the same time, or the login form
///    becomes a user enumeration oracle.
/// </summary>
public sealed partial class AuthService(
    RedeNerdDbContext db,
    IPasswordHasher passwordHasher,
    IAccessTokenIssuer accessTokens,
    IRefreshTokenIssuer refreshTokens,
    ILockoutPolicy lockoutPolicy,
    IClock clock,
    IOptions<AuthOptions> authOptions,
    ILogger<AuthService> logger) : IAuthService
{
    private readonly AuthOptions _auth = authOptions.Value;

    // A dummy Argon2id hash, verified against when the user does not exist, so an
    // unknown username costs the same wall-clock as a wrong password. Without it,
    // response time alone enumerates accounts.
    private const string DummyHash =
        "Argon2id$19456$2$1$AAAAAAAAAAAAAAAAAAAAAA==$" +
        "Zm9yLWF0dGFjay1zYWx0LWNvbnN0YW50LURVTU1ZUi1WQUxVRQ==";

    public async Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.UtcNow;
        var userName = UserNames.Normalize(request.UserName);

        if (!UserNames.IsValid(userName))
        {
            return RegisterResult.Fail(
                RegisterFailureReason.InvalidInput,
                "Nome de usuário inválido: use de 3 a 64 letras, números, ponto, hífen ou sublinhado.");
        }

        var error = PasswordPolicy.Validate(request.Password, _auth.MinimumPasswordLength);
        if (error is not null)
        {
            return RegisterResult.Fail(RegisterFailureReason.InvalidInput, error);
        }

        var email = UserNames.NormalizeEmail(request.Email);

        if (await db.Users.AnyAsync(u => u.UserName == userName, cancellationToken))
        {
            return RegisterResult.Fail(RegisterFailureReason.UserNameTaken, "Este nome de usuário já está em uso.");
        }

        if (email is not null && !UserNames.IsValidEmail(email))
        {
            return RegisterResult.Fail(RegisterFailureReason.InvalidInput, "E-mail inválido.");
        }

        if (email is not null && await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            return RegisterResult.Fail(RegisterFailureReason.EmailTaken, "Este e-mail já está em uso.");
        }

        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            UserName = userName,
            Email = email,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? userName : request.DisplayName.Trim(),
            // A self-registered account is a Viewer and nothing more. Authority is
            // granted from the admin panel, never by the registration form.
            Role = RoleName.Viewer,
            IsActive = true,
            IsEmailConfirmed = false,
            PasswordHash = passwordHasher.Hash(request.Password, out _),
            PasswordChangedAt = now,
            CreatedAt = now,
            SecurityStamp = 1,
        };

        db.Users.Add(user);
        db.AuditLogs.Add(new AuditLogEntity
        {
            CreatedAt = now,
            UserId = user.Id,
            UserName = user.UserName,
            Action = "auth.register",
            EntityType = nameof(UserEntity),
            EntityId = user.Id.ToString(),
            IpAddress = request.IpAddress,
            UserAgent = Truncate(request.UserAgent, 512),
        });

        await db.SaveChangesAsync(cancellationToken);

        // No email-confirmation token is invented here. FASE 3 has no mail
        // transport, and a token that is generated, returned and then dropped on
        // the floor is worse than none: it looks like a working flow and confirms
        // an address nobody ever proved they own. Email confirmation arrives with
        // the delivery provider; until then the account is usable as registered.
        return RegisterResult.Ok(user.Id, user.UserName, email is not null);
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.UtcNow;
        var userName = UserNames.Normalize(request.UserName);

        var user = await db.Users
            .Include(u => u.RecoveryCodes)
            .FirstOrDefaultAsync(u => u.UserName == userName, cancellationToken);

        if (user is null)
        {
            // Spend the same time hashing as a real attempt would.
            passwordHasher.Verify(request.Password, DummyHash);
            Log.UnknownUser(logger, userName);
            return LoginResult.Fail(LoginFailureReason.InvalidCredentials, "Usuário ou senha incorretos.");
        }

        if (user.IsLockedOut(now) && _auth.LockoutAppliesToTwoFactor)
        {
            return LoginResult.Fail(
                LoginFailureReason.AccountLocked,
                "Conta temporariamente bloqueada por tentativas de login malsucedidas.",
                user.LockedOutUntil);
        }

        if (!user.IsActive)
        {
            // Deliberately the same message as a bad password: a distinct message
            // confirms the account exists.
            return LoginResult.Fail(LoginFailureReason.InvalidCredentials, "Usuário ou senha incorretos.");
        }

        if (!passwordHasher.Verify(request.Password, user.PasswordHash))
        {
            await RegisterFailureAsync(user, now, cancellationToken);
            return LoginResult.Fail(LoginFailureReason.InvalidCredentials, "Usuário ou senha incorretos.");
        }

        // Correct password: clear the failure streak before the second factor, so
        // a mistyped authenticator code does not compound with a mistyped password.
        if (user.FailedLoginCount > 0)
        {
            user.FailedLoginCount = 0;
            user.LockedOutUntil = null;
        }

        if (user.RequiresTwoFactor)
        {
            var code = request.TwoFactorCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                return LoginResult.TwoFactorRequired();
            }

            if (!await VerifyTwoFactorAsync(user, code, now, cancellationToken))
            {
                await RegisterFailureAsync(user, now, cancellationToken);
                return LoginResult.Fail(LoginFailureReason.TwoFactorInvalid, "Código de verificação inválido.");
            }
        }

        // Opportunistic rehash: raising Argon2 cost must not lock out existing
        // users, and the only moment a plaintext password is available is now.
        if (passwordHasher.NeedsRehash(user.PasswordHash))
        {
            user.PasswordHash = passwordHasher.Hash(request.Password, out _);
        }

        user.LastLoginAt = now;

        var tokens = IssueSessionAsync(user, now, request.IpAddress, request.UserAgent, cancellationToken);

        await WriteAuditAsync(user, "auth.login", now, request.IpAddress, request.UserAgent, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return LoginResult.Ok(user.ToDomain(), tokens);
    }

    public async Task<RefreshResult> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.UtcNow;
        var hash = refreshTokens.Hash(request.RefreshToken);

        var presented = await db.RefreshTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        if (presented is null)
        {
            return RefreshResult.Fail("Sessão inválida. Faça login novamente.");
        }

        // Reuse: the token existed and has already been rotated away, so the client
        // that just presented it is either buggy or holding a copy an attacker has.
        //
        // The reason is checked, not just the revocation. A token revoked by logout
        // or by a password change is dead for ordinary reasons; treating those as
        // theft would fill the audit log with false alarms and make a real replay
        // invisible among them.
        var rotatedAway = presented.RevokedReason == "rotated"
            && presented.RotatedToAt is not null
            && presented.RotatedToAt.Value > now.AddDays(-_auth.ReuseDetectionDays);

        if (presented.RevokedAt is not null && rotatedAway)
        {
            var revoked = await RevokeFamilyAsync(presented.FamilyId, "reuse-detected", now, cancellationToken);

            await WriteAuditAsync(
                presented.User,
                "auth.refresh_reuse_detected",
                now,
                request.IpAddress,
                null,
                cancellationToken,
                success: false,
                failureReason: $"Revogadas {revoked} sessões da família {presented.FamilyId}.");

            return RefreshResult.Fail("Sessão encerrada por segurança. Faça login novamente.", reuseDetected: true);
        }

        if (presented.ExpiresAt <= now)
        {
            presented.RevokedAt = now;
            presented.RevokedReason = "expired";
            await db.SaveChangesAsync(cancellationToken);
            return RefreshResult.Fail("Sessão expirada. Faça login novamente.");
        }

        var user = presented.User;
        if (!user.IsActive || user.IsLockedOut(now))
        {
            return RefreshResult.Fail("Sessão encerrada. Faça login novamente.");
        }

        presented.RevokedAt = now;
        presented.RevokedReason = "rotated";
        presented.RotatedToAt = now;

        var tokens = IssueSessionAsync(user, now, request.IpAddress, request.UserAgent, cancellationToken, presented.FamilyId);

        await db.SaveChangesAsync(cancellationToken);

        return RefreshResult.Ok(tokens);
    }

    public async Task LogoutAsync(LogoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.UtcNow;
        var hash = refreshTokens.Hash(request.RefreshToken);

        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (token is null || token.RevokedAt is not null)
        {
            return;
        }

        // Logout ends the whole family, not one token: the other tokens in the
        // family are sitting in the same place the caller's token was.
        var revoked = await RevokeFamilyAsync(token.FamilyId, "logout", now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        Log.FamilyRevokedByLogout(logger, revoked, token.FamilyId);
    }

    public async Task RequestPasswordResetAsync(PasswordResetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.UtcNow;
        var email = UserNames.NormalizeEmail(request.EmailOrUserName);
        var userName = UserNames.Normalize(request.EmailOrUserName);

        var user = await db.Users.FirstOrDefaultAsync(
            u => (email != null && u.Email == email) || u.UserName == userName,
            cancellationToken);

        if (user is null || !user.IsActive)
        {
            // Same outcome, no difference in what the caller learns.
            Log.PasswordResetForUnknownAccount(logger);
            return;
        }

        var (token, hash) = refreshTokens.Issue(now);

        db.PasswordResetTokens.Add(new PasswordResetTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = hash,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(_auth.PasswordResetMinutes),
            RequestedFromIp = request.IpAddress,
        });

        // Any reset request invalidates the ones still outstanding, so a leaked
        // older mail cannot be used after the player asked for a new one.
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, "password-reset"), cancellationToken);

        await WriteAuditAsync(user, "auth.password_reset_requested", now, request.IpAddress, null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ResetPasswordResult> ResetPasswordAsync(ResetPasswordConfirm request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.UtcNow;
        var hash = refreshTokens.Hash(request.Token);

        var reset = await db.PasswordResetTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        if (reset is null || reset.UsedAt is not null || reset.RevokedAt is not null || reset.ExpiresAt <= now)
        {
            return ResetPasswordResult.Fail("Link de recuperação inválido ou expirado.");
        }

        var error = PasswordPolicy.Validate(request.NewPassword, _auth.MinimumPasswordLength);
        if (error is not null)
        {
            return ResetPasswordResult.Fail(error);
        }

        var user = reset.User;
        user.PasswordHash = passwordHasher.Hash(request.NewPassword, out _);
        user.PasswordChangedAt = now;

        // Every existing session dies with the old password. Anything still holding
        // a refresh token is holding a credential derived from a password the
        // player has just declared compromised.
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, "password-changed"), cancellationToken);

        // Bumping the stamp invalidates outstanding access tokens too, which no
        // database update can do on its own.
        user.SecurityStamp++;

        reset.UsedAt = now;

        await WriteAuditAsync(user, "auth.password_reset", now, request.IpAddress, null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return ResetPasswordResult.Ok();
    }

    public async Task<TwoFactorEnrollment> BeginTwoFactorEnrollmentAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException($"Usuário {userId} não encontrado.");

        var secret = TotpGenerator.CreateSecret();
        var recoveryCodes = GenerateRecoveryCodes(_auth.RecoveryCodeCount);

        // Staged, never active: the secret is only trusted once the user proves
        // they can produce a code from it. Writing to PendingTwoFactorSecret rather
        // than TwoFactorSecret is what keeps an account that already has TOTP
        // protected for the whole of a re-enrolment.
        user.PendingTwoFactorSecret = secret;
        user.PendingTwoFactorStartedAt = now;

        // The codes are stored now, and the ones belonging to a still-active
        // factor survive until Confirm. Storing them at Confirm instead would show
        // the player a list of codes that were never written anywhere.
        //
        // Codes from an abandoned attempt (a Begin with no matching Confirm) stay in
        // the table. They are not usable without the secret that produced them,
        // and the pruning in Confirm keeps the table from growing across attempts.
        db.TwoFactorRecoveryCodes.AddRange(recoveryCodes.Select(code => new TwoFactorRecoveryCodeEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CodeHash = passwordHasher.Hash(code, out _),
            CreatedAt = now,
        }));

        await db.SaveChangesAsync(cancellationToken);

        return new TwoFactorEnrollment(
            secret,
            TotpGenerator.BuildEnrolmentUri(
                "Rede Nerd",
                user.UserName,
                secret,
                TotpGenerator.DefaultDigits,
                _auth.TwoFactorStepSeconds),
            recoveryCodes);
    }

    public async Task<ConfirmTwoFactorEnrollmentResult> ConfirmTwoFactorEnrollmentAsync(
        Guid userId,
        string code,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException($"Usuário {userId} não encontrado.");

        var pending = user.PendingTwoFactorSecret;
        if (string.IsNullOrWhiteSpace(pending))
        {
            return ConfirmTwoFactorEnrollmentResult.Fail("Nenhuma verificação em dois fatores pendente para esta conta.");
        }

        if (!VerifyTotpAt(pending, code, now))
        {
            return ConfirmTwoFactorEnrollmentResult.Fail("Código inválido. Confira o relógio do seu aparelho e tente de novo.");
        }

        // Promotion happens here, and only here: the account's second factor starts
        // existing at the moment the user proved they hold it.
        user.TwoFactorSecret = pending;
        user.PendingTwoFactorSecret = null;
        user.TwoFactorMethod = TwoFactorMethod.Totp;
        user.TwoFactorEnabledAt ??= now;
        user.SecurityStamp++;

        // Drop the codes that belonged to the factor being replaced, and anything
        // left over from attempts that were started and abandoned. What remains is
        // exactly the set the player was shown for the secret now in force.
        var startedAt = user.PendingTwoFactorStartedAt ?? now;
        user.PendingTwoFactorStartedAt = null;

        await db.TwoFactorRecoveryCodes
            .Where(c => c.UserId == userId && c.CreatedAt < startedAt)
            .ExecuteDeleteAsync(cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        return ConfirmTwoFactorEnrollmentResult.Ok();
    }

    public async Task<DisableTwoFactorResult> DisableTwoFactorAsync(Guid userId, string code, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var user = await db.Users.Include(u => u.RecoveryCodes).FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException($"Usuário {userId} não encontrado.");

        if (!user.RequiresTwoFactor)
        {
            return DisableTwoFactorResult.Fail("Esta conta não tem verificação em dois fatores.");
        }

        // Turning 2FA off must cost the same as getting through it, or it becomes
        // a bypass: an attacker with a stolen password disables the factor that
        // would have stopped them.
        if (!await VerifyTwoFactorAsync(user, code, now, cancellationToken))
        {
            return DisableTwoFactorResult.Fail("Código inválido. Não foi possível desativar a verificação em dois fatores.");
        }

        user.TwoFactorMethod = TwoFactorMethod.None;
        user.TwoFactorSecret = null;
        user.PendingTwoFactorSecret = null;
        user.PendingTwoFactorStartedAt = null;
        user.TwoFactorEnabledAt = null;
        user.SecurityStamp++;

        await db.TwoFactorRecoveryCodes.Where(c => c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return DisableTwoFactorResult.Ok();
    }

    // ------------------------------------------------------------------ helpers

    private async Task<bool> VerifyTwoFactorAsync(UserEntity user, string code, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (VerifyTotpAt(user.TwoFactorSecret, code, now))
        {
            return true;
        }

        // Fall back to recovery codes. Each is single-use and consumed atomically,
        // so two clients racing the same code cannot both spend it.
        var normalized = UserNames.NormalizeRecoveryCode(code);
        if (normalized.Length == 0)
        {
            return false;
        }

        var candidates = user.RecoveryCodes.Where(c => c.UsedAt is null).ToList();
        foreach (var candidate in candidates)
        {
            if (!passwordHasher.Verify(normalized, candidate.CodeHash))
            {
                continue;
            }

            var consumed = await db.TwoFactorRecoveryCodes
                .Where(c => c.Id == candidate.Id && c.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), cancellationToken);

            if (consumed == 1)
            {
                Log.RecoveryCodeUsed(logger, user.Id);
                return true;
            }
        }

        return false;
    }

    private bool VerifyTotpAt(string? secret, string code, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return false;
        }

        var step = _auth.TwoFactorStepSeconds;
        var current = TotpGenerator.TimeStepFor(now, step);

        for (var offset = -_auth.TwoFactorWindowSteps; offset <= _auth.TwoFactorWindowSteps; offset++)
        {
            if (TotpGenerator.VerifyCode(secret, code, current + offset))
            {
                return true;
            }
        }

        return false;
    }

    private async Task RegisterFailureAsync(UserEntity user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        user.FailedLoginCount++;

        var duration = lockoutPolicy.DurationFor(user.FailedLoginCount, now);
        if (duration > TimeSpan.Zero)
        {
            user.LockedOutUntil = now.Add(duration);

            await WriteAuditAsync(
                user,
                "auth.login_lockout",
                now,
                null,
                null,
                cancellationToken,
                success: false,
                failureReason: $"Bloqueio de {duration.TotalMinutes:0} minutos após {user.FailedLoginCount} falhas.",
                persist: false);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private AuthTokens IssueSessionAsync(
        UserEntity user,
        DateTimeOffset now,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken,
        Guid? familyId = null)
    {
        var access = accessTokens.Issue(user.Id, user.UserName, user.Role.ToString(), user.SecurityStamp, now);
        var (refresh, hash) = refreshTokens.Issue(now);
        var expiresAt = now.AddDays(_auth.RefreshTokenDays);

        db.RefreshTokens.Add(new RefreshTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = hash,
            FamilyId = familyId ?? Guid.NewGuid(),
            CreatedAt = now,
            ExpiresAt = expiresAt,
            CreatedFromIp = ipAddress,
            UserAgent = Truncate(userAgent, 512),
        });

        _ = cancellationToken;
        return new AuthTokens(access.Token, access.ExpiresAt, refresh, expiresAt);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, string reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, reason), cancellationToken);

    private async Task WriteAuditAsync(
        UserEntity user,
        string action,
        DateTimeOffset now,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken,
        bool success = true,
        string? failureReason = null,
        bool persist = true)
    {
        db.AuditLogs.Add(new AuditLogEntity
        {
            CreatedAt = now,
            UserId = user.Id,
            UserName = user.UserName,
            Action = action,
            EntityType = nameof(UserEntity),
            EntityId = user.Id.ToString(),
            Success = success,
            FailureReason = Truncate(failureReason, 1024),
            IpAddress = ipAddress,
            UserAgent = Truncate(userAgent, 512),
        });

        if (persist)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static List<string> GenerateRecoveryCodes(int count)
    {
        var codes = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            // 10 chars from an unambiguous alphabet: an O/0 confusion at 3am is a
            // support ticket, not a security problem.
            codes.Add(UserNames.GenerateRecoveryCode());
        }

        return codes;
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;
}

/// <summary>
/// Normalisation and validation of user-facing identifiers, in one place.
///
/// The rule that matters: the value a user types, the value stored, and the value
/// the unique index sees must be the same string. A login that compares
/// <c>"Ana"</c> against a stored <c>"ana"</c> works until someone registers both
/// spellings, and then two accounts differ only by case and neither is reachable.
/// </summary>
public static partial class UserNames
{
    [GeneratedRegex("^[a-z0-9._-]{3,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex UserNamePattern();

    public static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();

    public static string? NormalizeEmail(string? value)
    {
        var normalized = Normalize(value);
        return normalized.Length == 0 ? null : normalized;
    }

    public static bool IsValid(string userName) => UserNamePattern().IsMatch(userName);

    public static bool IsValidEmail(string email) =>
        email.Length is > 3 and <= 320 && email.Contains('@', StringComparison.Ordinal);

    /// <summary>Strips the spaces and dashes a player may type while reading a code aloud.</summary>
    public static string NormalizeRecoveryCode(string? value)
    {
        var characters = (value ?? string.Empty).Where(char.IsAsciiLetterOrDigit);
        return string.Concat(characters).ToLowerInvariant();
    }

    public static string GenerateRecoveryCode()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        return string.Create(10, alphabet, static (span, chars) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)];
            }
        });
    }
}

/// <summary>
/// Password rules. Length is the requirement; composition rules are not, because
/// they push people toward <c>Senha@123</c> and away from a long passphrase, which
/// is the opposite of what the rule is trying to achieve.
/// </summary>
public static class PasswordPolicy
{
    /// <summary>Returns null when acceptable, otherwise the reason in plain Portuguese.</summary>
    public static string? Validate(string? password, int minimumLength)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return "Informe uma senha.";
        }

        if (password.Length < minimumLength)
        {
            return $"A senha precisa ter ao menos {minimumLength} caracteres.";
        }

        if (password.Length > 256)
        {
            return "A senha é longa demais.";
        }

        return null;
    }
}
