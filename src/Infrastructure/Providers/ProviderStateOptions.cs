using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Abstractions;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;

namespace RedeNerd.Infrastructure.Providers;

public sealed class ProviderStateOptions
{
    public const string SectionName = "ProviderState";

    /// <summary>
    /// How often the flags are re-read. This exists so a toggle in the admin panel is
    /// picked up by *other* instances of the API without a restart; the instance that
    /// performed the toggle applies it to its own cache immediately.
    /// </summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Enable/disable state persisted in <c>provider_states</c> and cached in memory.
///
/// The cache is the point, not an optimisation nobody asked for: a search fans out to
/// every provider before it can draw a single result card, so answering "is this
/// provider on" from the database would put the slowest query on the page's critical
/// path once per provider. The cache is refreshed in the background, and the write
/// path updates it before returning, so a toggle is visible to the person who made it
/// immediately and to everyone else within one refresh interval.
///
/// A provider with no row is treated as enabled. <c>provider_states</c> is seeded with
/// the known providers at startup, so a missing row means a provider this build has
/// never heard of rather than one an operator switched off — and defaulting to
/// disabled would hide it silently instead.
/// </summary>
public sealed class PostgresProviderStateStore(
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<PostgresProviderStateStore> logger) : IProviderStateStore
{
    private volatile Dictionary<string, bool> flags = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled(string providerId) =>
        !flags.TryGetValue(providerId, out var enabled) || enabled;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>();

        var rows = await db.ProviderStates
            .AsNoTracking()
            .Select(p => new { p.ProviderId, p.IsEnabled })
            .ToListAsync(cancellationToken);

        // Replaced rather than mutated: a search reading the dictionary mid-refresh must
        // see one consistent generation of flags, never a half-applied mixture.
        flags = rows.ToDictionary(r => r.ProviderId, r => r.IsEnabled, StringComparer.OrdinalIgnoreCase);

        if (logger.IsEnabled(LogLevel.Debug))
        {
            Log.Refreshed(logger, rows.Count, rows.Count(static r => !r.IsEnabled));
        }
    }

    public async Task SetEnabledAsync(
        string providerId,
        bool enabled,
        Guid? changedByUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>();
        var now = clock.UtcNow;

        var row = await db.ProviderStates.FirstOrDefaultAsync(p => p.ProviderId == providerId, cancellationToken);
        if (row is null)
        {
            // A provider configured but never seeded — an FTB entry added to
            // configuration, say. Creating the row is what makes the toggle
            // durable; refusing it would make the button silently do nothing.
            row = new ProviderStateEntity
            {
                ProviderId = providerId,
                DisplayName = providerId,
                SortOrder = 0,
            };

            db.ProviderStates.Add(row);
        }

        row.IsEnabled = enabled;
        row.UpdatedAt = now;
        row.UpdatedByUserId = changedByUserId;

        await db.SaveChangesAsync(cancellationToken);

        // Apply to the cache only after the row is committed, so a failed write
        // cannot leave this instance disagreeing with the database.
        var copy = new Dictionary<string, bool>(flags, StringComparer.OrdinalIgnoreCase)
        {
            [providerId] = enabled,
        };

        flags = copy;

        Log.Toggled(logger, providerId, enabled);
    }
}

/// <summary>
/// Keeps the cache honest across instances.
///
/// Only the instance that performed a toggle learns about it immediately; without
/// this, a second API node would keep serving a provider an operator just switched
/// off until it restarted — and an operator who turns a provider off expects it to
/// stop being called now, not after the next deploy.
/// </summary>
public sealed class ProviderStateRefreshService(
    IServiceScopeFactory scopes,
    IOptions<ProviderStateOptions> options,
    ILogger<ProviderStateRefreshService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.RefreshInterval;

        // Guarded: an unhandled exception in a BackgroundService takes the process
        // down in .NET, and a cache refresh failing must not be able to stop the API.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                var store = scopes.CreateScope().ServiceProvider.GetRequiredService<IProviderStateStore>();
                await store.RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.RefreshFailed(logger, ex);
            }
        }
    }
}

internal static partial class Log
{
    [LoggerMessage(LogLevel.Debug, "Estado de {Count} provider(s) lido; {Disabled} desativado(s).")]
    public static partial void Refreshed(ILogger logger, int count, int disabled);

    [LoggerMessage(LogLevel.Information, "Provider {ProviderId} alternado para {Enabled} no painel administrativo.")]
    public static partial void Toggled(ILogger logger, string providerId, bool enabled);

    [LoggerMessage(LogLevel.Debug, "Provider {ProviderId} sem credencial ativa; a chamada seguirá sem chave.")]
    public static partial void NoCredential(ILogger logger, string providerId);

    [LoggerMessage(LogLevel.Warning, "Falha ao renovar o estado dos providers; o cache anterior segue em uso.")]
    public static partial void RefreshFailed(ILogger logger, Exception exception);
}
