using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Providers;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;

namespace RedeNerd.Infrastructure.Providers;

/// <summary>
/// Reads provider keys out of <c>provider_credentials</c>, decrypting them at the
/// moment of use.
///
/// The key is never cached here and never returned to a caller that could hold on to
/// it: a provider call reads it, uses it as a header, and forgets it. A decrypted key
/// sitting in a long-lived object is one database dump away from being in a log file.
///
/// The fingerprint, on the other hand, is derived from the plaintext and is safe to
/// show and to log — it is how an operator tells "the key I stored" from "some other
/// key" without the panel ever being able to display the value.
/// </summary>
public sealed class PostgresProviderCredentialReader(
    IDbContextFactory<RedeNerdDbContext> dbFactory,
    ISecretProtector protector,
    IClock clock,
    ILogger<PostgresProviderCredentialReader> logger) : IProviderCredentialReader
{
    public async Task<string?> GetApiKeyAsync(string providerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        // A context per read, from the factory, because this reader is a singleton:
        // the CurseForge provider is resolved inside the singleton registry, and a
        // reader that held one DbContext would share it across every concurrent
        // provider call — which EF forbids, and which surfaces as a random "second
        // operation started on this context" instead of the wiring mistake it is.
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var credential = await db.ProviderCredentials
            .Where(c => c.ProviderId == providerId && c.IsActive)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (credential is null)
        {
            Log.NoCredential(logger, providerId);
            return null;
        }

        var plaintext = protector.Unprotect(credential.ProtectedValue);

        // Last-used is written inline rather than through a tracked entity: this is
        // read from the request path, and a save that fails here must not fail the
        // provider call that was already about to succeed.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE provider_credentials
               SET "LastUsedAt" = {clock.UtcNow}
             WHERE "Id" = {credential.Id}
            """,
            cancellationToken);

        return plaintext;
    }
}
