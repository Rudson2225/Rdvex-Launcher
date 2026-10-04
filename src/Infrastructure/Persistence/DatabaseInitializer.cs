using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using RedeNerd.Application.Abstractions;
using RedeNerd.Domain.Identity;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Persistence.Entities;
using RedeNerd.Infrastructure.Providers;

namespace RedeNerd.Infrastructure.Persistence;

/// <summary>
/// Applies migrations at startup and seeds the reference data.
///
/// Migrations only, never <c>EnsureCreated</c> (§10). The seed is deliberately
/// minimal: roles and permissions are code, not rows, and the first SuperAdmin
/// exists only when an operator supplies credentials through the environment.
/// Nothing here invents a usable account for an attacker who finds the API first.
/// </summary>
public sealed class DatabaseInitializer(
    RedeNerdDbContext db,
    IConfiguration configuration,
    IClock clock,
    IProviderStateStore providerStates,
    ILogger<DatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count > 0)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                var names = string.Join(", ", pending);
                Log.ApplyingMigrations(logger, pending.Count, names);
            }

            await db.Database.MigrateAsync(cancellationToken);
        }
        else
        {
            Log.DatabaseUpToDate(logger);
        }

        await SeedReferenceDataAsync(cancellationToken);
        await RefreshProviderStateAsync(cancellationToken);
    }

    /// <summary>
    /// Re-runs the reference seed and re-hydrates the provider state cache.
    ///
    /// Public, and separate from <see cref="InitializeAsync"/>, because a test that
    /// empties the tables needs the same reference data a fresh deployment would
    /// have. Duplicating the seed inside the test fixture would be the obvious
    /// alternative and it is the wrong one: a second copy of the seed is a second
    /// thing to forget to update, and the failure it causes — a fixture that seeds
    /// rows the product no longer seeds — is invisible until a test asserts against
    /// a table nobody writes to in production any more.
    /// </summary>
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await SeedReferenceDataAsync(cancellationToken);
        await RefreshProviderStateAsync(cancellationToken);
    }

    /// <summary>
    /// After the seed, never before: the flags the registry reads come from a cache
    /// hydrated here, and a cache filled before the providers were seeded would
    /// answer "no row" for every one of them and treat them all as enabled — right
    /// by accident today, and silently wrong the day a provider is seeded disabled.
    /// </summary>
    private Task RefreshProviderStateAsync(CancellationToken cancellationToken) =>
        providerStates.RefreshAsync(cancellationToken);

    private async Task SeedReferenceDataAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;

        // The known providers start enabled so a fresh deployment can actually
        // serve a search; the operator can switch any of them off in the panel.
        var known = new[]
        {
            ("network", "Nossa Rede", 0),
            ("curseforge", "CurseForge", 1),
        };

        foreach (var (id, displayName, order) in known)
        {
            var exists = await db.ProviderStates.AnyAsync(p => p.ProviderId == id, cancellationToken);
            if (exists)
            {
                continue;
            }

            db.ProviderStates.Add(new ProviderStateEntity
            {
                ProviderId = id,
                DisplayName = displayName,
                SortOrder = order,
                IsEnabled = true,
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await SeedNetworkCatalogueAsync(now, cancellationToken);
        await SeedFirstAdministratorAsync(now, cancellationToken);
    }

    private async Task SeedNetworkCatalogueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var pack in ReferenceCatalogue)
        {
            var exists = await db.ModpackProjects.AnyAsync(
                p => p.ProviderId == ModpackSources.NetworkId && p.ExternalId == pack.ExternalId,
                cancellationToken);

            if (exists)
            {
                continue;
            }

            var project = new ModpackProjectEntity
            {
                Id = Guid.NewGuid(),
                ProviderId = ModpackSources.NetworkId,
                Source = ModpackSources.NetworkId,
                ExternalId = pack.ExternalId,
                Slug = pack.Slug,
                Name = pack.Name,
                Description = pack.Description,
                MinecraftVersions = [.. pack.MinecraftVersions],
                Loaders = [.. pack.Loaders],
                DownloadCount = pack.DownloadCount,
                CreatedAt = now,
                UpdatedAt = now,
            };

            db.ModpackProjects.Add(project);

            foreach (var packVersion in pack.Versions)
            {
                var version = new ModpackVersionEntity
                {
                    Id = Guid.NewGuid(),
                    Project = project,
                    ExternalVersionId = packVersion.ExternalId,
                    Name = packVersion.Name,
                    MinecraftVersions = [.. pack.MinecraftVersions],
                    Loaders = [.. pack.Loaders],
                    ReleaseType = "release",
                    PublishedAt = now,
                    TotalSize = packVersion.Files.Sum(static file => file.Size),
                };

                db.ModpackVersions.Add(version);

                foreach (var packFile in packVersion.Files)
                {
                    db.ModpackFiles.Add(new ModpackFileEntity
                    {
                        Id = Guid.NewGuid(),
                        Version = version,
                        Path = packFile.Path,
                        DownloadUrl = packFile.Url,
                        Size = packFile.Size,
                        Hashes = JsonSerializer.Serialize(
                            new[] { new { algorithm = "sha512", value = packFile.Sha512, authoritative = true } }),
                        Source = ModpackSources.NetworkId,
                        IsRequired = true,
                    });
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static readonly SeedPack[] ReferenceCatalogue =
    [
        new(
            "rn-all-in-one",
            "rede-nerd-all-in-one",
            "Rede Nerd All In One",
            "Pacote completo da rede, com todos os mods essenciais em um único download e hashes verificados.",
            1280,
            ["1.20.1"],
            ["fabric"],
            [
                new("1.0.0", "1.0.0",
                [
                    new(
                        "mods/rn-core.jar",
                        "https://redenerd.example/modpacks/rn-all-in-one/1.0.0/rn-core.jar",
                        1_048_576,
                        "5b4464b3cd5f2a1924552a0cf84f9ddf7d60adf586b5d21bacf2a207eb607fc3380ee1e766d48cb5740f68d843958958253e11e2f62a6e0253136dea6479151a"),
                ]),
            ]),
        new(
            "rn-essentials",
            "rede-nerd-essentials",
            "Rede Nerd Essentials",
            "Base mínima para jogar na rede: apenas o que é necessário para começar.",
            640,
            ["1.20.1"],
            ["fabric"],
            [
                new("1.0.0", "1.0.0",
                [
                    new(
                        "mods/rn-essentials.jar",
                        "https://redenerd.example/modpacks/rn-essentials/1.0.0/rn-essentials.jar",
                        524_288,
                        "7377fe78cd31958a93960f04824fcafcc8642d88cd6f9e6f04b3bbc695c5210c8011e52590d60d8ed8ce50aaa58ec02e5f28004fddf237d380ddadfb34073d89"),
                ]),
            ]),
    ];

    private async Task SeedFirstAdministratorAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var userName = configuration["Bootstrap:AdminUserName"];
        var password = configuration["Bootstrap:AdminPassword"];
        if (!string.IsNullOrWhiteSpace(userName) && !string.IsNullOrWhiteSpace(password))
        {
            if (await db.Users.AnyAsync(u => u.Role == RoleName.SuperAdmin, cancellationToken))
            {
                Log.AdminBootstrapSkipped(logger);
                return;
            }

            var hasher = new Security.PasswordHasher();
            var normalized = Auth.UserNames.Normalize(userName);

            db.Users.Add(new UserEntity
            {
                Id = Guid.NewGuid(),
                UserName = normalized,
                Email = Auth.UserNames.NormalizeEmail(configuration["Bootstrap:AdminEmail"]),
                DisplayName = configuration["Bootstrap:AdminDisplayName"] ?? "Administrador",
                Role = RoleName.SuperAdmin,
                IsActive = true,
                IsEmailConfirmed = true,
                PasswordHash = hasher.Hash(password, out _),
                PasswordChangedAt = now,
                CreatedAt = now,
                SecurityStamp = 1,
            });

            db.AuditLogs.Add(new AuditLogEntity
            {
                CreatedAt = now,
                UserName = normalized,
                Action = "auth.bootstrap_admin",
                EntityType = "UserEntity",
                Detail = "SuperAdmin criado a partir da configuração de bootstrap.",
            });

            await db.SaveChangesAsync(cancellationToken);
            Log.AdminBootstrapped(logger);
        }
    }

    private sealed record SeedPack(
        string ExternalId,
        string Slug,
        string Name,
        string Description,
        long DownloadCount,
        string[] MinecraftVersions,
        string[] Loaders,
        SeedVersion[] Versions);

    private sealed record SeedVersion(string ExternalId, string Name, SeedFile[] Files);

    private sealed record SeedFile(string Path, string Url, long Size, string Sha512);
}