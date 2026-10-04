using Microsoft.Extensions.Logging;

namespace RedeNerd.Infrastructure.Persistence;

/// <summary>Source-generated log messages for startup and migration.</summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 3001,
        Level = LogLevel.Information,
        Message = "Aplicando {Count} migração(ões) pendente(s): {Migrations}")]
    public static partial void ApplyingMigrations(ILogger logger, int count, string migrations);

    [LoggerMessage(
        EventId = 3002,
        Level = LogLevel.Information,
        Message = "Banco de dados já está na versão mais recente.")]
    public static partial void DatabaseUpToDate(ILogger logger);

    [LoggerMessage(
        EventId = 3003,
        Level = LogLevel.Warning,
        Message = "Já existe um SuperAdmin; o bootstrap de administrador foi ignorado.")]
    public static partial void AdminBootstrapSkipped(ILogger logger);

    [LoggerMessage(
        EventId = 3004,
        Level = LogLevel.Information,
        Message = "SuperAdmin inicial criado a partir da configuração de bootstrap.")]
    public static partial void AdminBootstrapped(ILogger logger);
}
