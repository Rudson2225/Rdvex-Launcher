using Microsoft.Extensions.Logging;

namespace RedeNerd.Infrastructure.Users;

/// <summary>
/// Source-generated log messages for account administration.
///
/// An administrative change is one of the few events worth a permanent record
/// that a human reads, so the wording says who acted and what changed rather than
/// leaving the correlation to the database row.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 2101,
        Level = LogLevel.Information,
        Message = "Conta {TargetUserId} atualizada por {ActingUserId}.")]
    public static partial void UserUpdated(ILogger logger, Guid targetUserId, Guid actingUserId);

    [LoggerMessage(
        EventId = 2102,
        Level = LogLevel.Warning,
        Message = "Papel da conta {TargetUserId} alterado de {OldRole} para {NewRole} por {ActingUserId}.")]
    public static partial void RoleChanged(ILogger logger, Guid targetUserId, string oldRole, string newRole, Guid actingUserId);
}
