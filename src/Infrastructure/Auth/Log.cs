using Microsoft.Extensions.Logging;

namespace RedeNerd.Infrastructure.Auth;

/// <summary>
/// Source-generated log messages for the auth service.
///
/// Generated rather than written inline because the auth path logs on every failed
/// login: a template that is parsed and formatted per call is work an attacker can
/// make happen at will. Note what is *not* here — no password, no token, no 2FA
/// code, in any overload (§11 control 9).
/// </summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Information,
        Message = "Tentativa de login para usuário inexistente {UserName}.")]
    public static partial void UnknownUser(ILogger logger, string userName);

    [LoggerMessage(
        EventId = 2002,
        Level = LogLevel.Information,
        Message = "Pedido de recuperação de senha para conta inexistente ou inativa.")]
    public static partial void PasswordResetForUnknownAccount(ILogger logger);

    [LoggerMessage(
        EventId = 2003,
        Level = LogLevel.Warning,
        Message = "Código de recuperação usado pelo usuário {UserId}.")]
    public static partial void RecoveryCodeUsed(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = 2004,
        Level = LogLevel.Information,
        Message = "Logout encerrou {RevokedCount} sessões da família {FamilyId}.")]
    public static partial void FamilyRevokedByLogout(ILogger logger, int revokedCount, Guid familyId);
}
