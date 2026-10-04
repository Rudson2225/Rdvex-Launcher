using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Providers.RateLimiting;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;

namespace RedeNerd.Infrastructure.Providers.Network;

/// <summary>
/// Our own modpack catalogue, exposed as a provider like any other.
///
/// The network's packs are not special-cased anywhere in the product: they are rows in
/// <c>modpack_projects</c> read through the same <see cref="IModpackProvider"/> contract
/// as CurseForge, which is the only reason "add FTB next year" is a
/// config row instead of a change to search, install and the admin panel.
///
/// It is still a provider in the full sense: a network pack is identified as
/// <c>(network, external id)</c> like everything else, so a network project and a
/// CurseForge project that happen to share an id never collapse into one entry in a
/// result page or one row in an instance manifest.
/// </summary>
public sealed class NetworkProvider(
    IDbContextFactory<RedeNerdDbContext> dbFactory,
    IProviderStateStore stateStore,
    ILogger<NetworkProvider> logger,
    IServiceScopeFactory scopeFactory) : IModpackProvider
{
    public string Id => ModpackSources.NetworkId;

    public string DisplayName => "Nossa Rede";

    public bool IsEnabled => stateStore.IsEnabled(Id);

    public ProviderCapabilities Capabilities =>
        ProviderCapabilities.Search |
        ProviderCapabilities.Versions |
        ProviderCapabilities.Dependencies |
        ProviderCapabilities.DirectDownloadUrls |
        ProviderCapabilities.AuthoritativeHashes |
        ProviderCapabilities.SignedManifests |
        ProviderCapabilities.Pagination;

    /// <summary>
    /// Our own database: no third-party budget to spend, so the limit here is about
    /// this process, not about being a good citizen somewhere else.
    /// </summary>
    public ProviderRateLimit RateLimit { get; } = ProviderRateLimits.Network;

    public async Task<ModpackSearchResult> SearchAsync(ModpackSearchRequest request, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return ModpackSearchResult.Empty;
        }

        // A context per call, from the factory. The provider is a singleton because the
        // registry is, and a singleton holding one DbContext for its lifetime would be
        // shared by every concurrent search — which EF forbids, and which fails in
        // production as a random "second operation started on this context" rather than
        // as the wiring mistake it is.
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var page = Math.Max(0, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        IQueryable<ModpackProjectEntity> query = db.ModpackProjects
            .AsNoTracking()
            .Where(p => p.ProviderId == Id);

        // Scoped to this provider unconditionally, even though the request's Sources
        // filter can also name sources. A row with provider_id "network" is this
        // provider's business; letting a source filter widen the query past the
        // provider boundary is how one provider ends up serving another's rows.
        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            var pattern = $"%{Escape(request.Query)}%";
            query = query.Where(p => EF.Functions.ILike(p.Name, pattern)
                || (p.Description != null && EF.Functions.ILike(p.Description, pattern))
                || (p.Slug != null && EF.Functions.ILike(p.Slug, pattern)));
        }

        if (request.MinecraftVersions.Count > 0)
        {
            var versions = request.MinecraftVersions;
            query = query.Where(p => p.MinecraftVersions.Any(v => versions.Contains(v)));
        }

        query = request.SortOrder switch
        {
            ModpackSortOrder.Popularity => query.OrderByDescending(p => p.DownloadCount).ThenBy(p => p.Name),
            ModpackSortOrder.RecentlyUpdated => query.OrderByDescending(p => p.UpdatedAt ?? p.CreatedAt).ThenBy(p => p.Name),
            ModpackSortOrder.NameAscending => query.OrderBy(p => p.Name),
            _ => query.OrderByDescending(p => p.DownloadCount).ThenBy(p => p.Name),
        };

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .Skip(page * pageSize)
            .Take(pageSize)
            .Select(p => new
            {
                p.ExternalId,
                p.Slug,
                p.Name,
                p.Description,
                p.IconUrl,
                p.LicenseId,
                p.LicenseName,
                p.LicenseUrl,
                p.MinecraftVersions,
                p.Loaders,
                p.WebsiteUrl,
                p.SourceUrl,
                p.DownloadCount,
                p.UpdatedAt,
                LatestVersionName = p.Versions
                    .OrderByDescending(v => v.PublishedAt ?? DateTimeOffset.MinValue)
                    .Select(v => v.Name)
                    .FirstOrDefault(),
                LatestVersionId = p.Versions
                    .OrderByDescending(v => v.PublishedAt ?? DateTimeOffset.MinValue)
                    .Select(v => v.ExternalVersionId)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new ModpackSearchItem
        {
            Project = new ModpackProject
            {
                Id = Identity(row.ExternalId),
                Name = row.Name,
                Slug = row.Slug,
                Description = row.Description,
                IconUrl = row.IconUrl,
                License = License(row.LicenseId, row.LicenseName, row.LicenseUrl),
                MinecraftVersions = row.MinecraftVersions,
                Loaders = row.Loaders.Select(ModpackLoaders.Parse).Where(static l => l != ModpackLoader.Unknown).Distinct().ToArray(),
                WebsiteUrl = row.WebsiteUrl,
                SourceUrl = row.SourceUrl,
                DownloadCount = row.DownloadCount,
                UpdatedAt = row.UpdatedAt,
            },
            LatestVersionName = row.LatestVersionName,
            LatestVersionId = row.LatestVersionId,
            MinecraftVersions = row.MinecraftVersions,
            Loaders = row.Loaders.Select(ModpackLoaders.Parse).Where(static l => l != ModpackLoader.Unknown).Distinct().ToArray(),
            UpdatedAt = row.UpdatedAt,
            DownloadCount = row.DownloadCount,
            IconUrl = row.IconUrl,
        }).ToArray();

        return new ModpackSearchResult
        {
            Items = items,
            TotalHits = total,
            Page = page,
            PageSize = pageSize,
        };
    }

    public async Task<ModpackProject?> GetProjectAsync(string projectId, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var row = await db.ModpackProjects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProviderId == Id && p.ExternalId == projectId, cancellationToken);

        return row is null ? null : ToProject(row);
    }

    public async Task<IReadOnlyList<ModpackVersion>> GetVersionsAsync(string projectId, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return [];
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await db.ModpackVersions
            .AsNoTracking()
            .Include(v => v.Files)
            .Include(v => v.Project)
            .Where(v => v.Project.ProviderId == Id && v.Project.ExternalId == projectId)
            .OrderByDescending(v => v.PublishedAt ?? DateTimeOffset.MinValue)
            .ToListAsync(cancellationToken);

        return [.. rows.Select(ToVersion)];
    }

    public async Task<ModpackVersion?> GetVersionAsync(string projectId, string versionId, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var row = await db.ModpackVersions
            .AsNoTracking()
            .Include(v => v.Files)
            .Include(v => v.Project)
            .FirstOrDefaultAsync(
                v => v.Project.ProviderId == Id && v.Project.ExternalId == projectId && v.ExternalVersionId == versionId,
                cancellationToken);

        return row is null ? null : ToVersion(row);
    }

    public async Task<DependencyResolutionResult> ResolveDependenciesAsync(
        ModpackVersion version,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        // Our packs are self-contained by design: a network version lists every file the
        // instance needs, including the mods, and has no edges pointing at other
        // projects. That is a property of what the network publishes, not a shortcut —
        // an empty graph with an explicit "nothing to resolve" diagnostic is a truthful
        // answer, and a graph that quietly omitted unresolvable requirements would not
        // be.
        var diagnostics = new List<DependencyDiagnostic>();

        if (version.Files.Count == 0)
        {
            diagnostics.Add(new DependencyDiagnostic
            {
                Severity = DependencyDiagnosticSeverity.Warning,
                Message = "Esta versão do modpack não possui arquivos catalogados.",
                Subject = version.Name,
                Remedy = "Verifique se a publicação foi concluída no painel administrativo.",
                ProjectId = version.ProjectId,
            });
        }

        var nodes = version.Files
            .Where(static f => !f.IsArchive)
            .Select(file => new ResolvedDependency
            {
                ProjectId = version.ProjectId,
                VersionId = version.ExternalVersionId,
                VersionName = version.Name,
                FileId = file.Path,
                FileName = Path.GetFileName(file.Path),
                DownloadUrl = file.DownloadUrl,
                Hashes = file.Hashes,
                Size = file.Size,
                Source = ModpackSource.Network,
            })
            .ToArray();

        return new DependencyResolutionResult
        {
            Success = !diagnostics.Any(static d => d.Severity == DependencyDiagnosticSeverity.Error),
            Graph = new DependencyGraph { Nodes = nodes },
            Diagnostics = diagnostics,
        };
    }

    public async Task<DownloadPlan> CreateDownloadPlanAsync(ModpackVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        if (version.Files.Count == 0)
        {
            return DownloadPlan.Empty(version.ProjectId, version.ExternalVersionId);
        }

        var items = new List<DownloadItem>(version.Files.Count);
        var diagnostics = new List<DependencyDiagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in version.Files)
        {
            var path = ModpackFile.NormalizePath(file.Path);

            // A duplicate path in a published version is a publication bug, not
            // something to resolve silently: the second file would overwrite the first
            // on the instance and the instance would verify against whichever hash
            // happened to be checked last.
            if (!seen.Add(path))
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"O arquivo {path} aparece mais de uma vez nesta versão.",
                    Subject = version.Name,
                    Remedy = "Corrija a publicação e gere uma nova versão.",
                    ProjectId = version.ProjectId,
                });

                continue;
            }

            if (string.IsNullOrWhiteSpace(file.DownloadUrl))
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"O arquivo {path} não tem URL de download.",
                    Subject = version.Name,
                    Remedy = "Republique a versão com os arquivos completos.",
                    ProjectId = version.ProjectId,
                });

                continue;
            }

            items.Add(new DownloadItem
            {
                Path = path,
                Url = file.DownloadUrl,
                Mirrors = file.Mirrors,
                Size = file.Size,
                Hashes = file.Hashes,
                IsArchive = file.IsArchive,
                Priority = DownloadPriority.Interactive,
                Source = ModpackSource.Network,
                License = file.License,
                VerificationPolicy = file.Hashes.Any(static h => h.IsAuthoritative)
                    ? FileVerificationPolicy.Enforce
                    : FileVerificationPolicy.Warn,
            });
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            NetworkLog.PlanBuilt(logger, version.ExternalVersionId, items.Count, diagnostics.Count);
        }

        return new DownloadPlan
        {
            ProjectId = version.ProjectId,
            VersionId = version.ExternalVersionId,
            VersionName = version.Name,
            Items = items,
            Diagnostics = diagnostics,
        };
    }

    internal static ModpackId Identity(string externalId) =>
        ModpackId.Create(ModpackSource.Network, externalId, ModpackSources.NetworkId);

    private static ModpackProject ToProject(ModpackProjectEntity row) => new()
    {
        Id = Identity(row.ExternalId),
        Name = row.Name,
        Slug = row.Slug,
        Description = row.Description,
        IconUrl = row.IconUrl,
        License = License(row.LicenseId, row.LicenseName, row.LicenseUrl),
        MinecraftVersions = row.MinecraftVersions,
        Loaders = [.. row.Loaders.Select(ModpackLoaders.Parse).Where(static l => l != ModpackLoader.Unknown).Distinct()],
        WebsiteUrl = row.WebsiteUrl,
        SourceUrl = row.SourceUrl,
        DownloadCount = row.DownloadCount,
        UpdatedAt = row.UpdatedAt,
    };

    private static ModpackVersion ToVersion(ModpackVersionEntity row) => new()
    {
        ProjectId = Identity(row.Project.ExternalId),
        ExternalVersionId = row.ExternalVersionId,
        Name = row.Name,
        MinecraftVersions = row.MinecraftVersions,
        Loaders = [.. row.Loaders.Select(ModpackLoaders.Parse).Where(static l => l != ModpackLoader.Unknown).Distinct()],
        ReleaseType = ReleaseTypes.Parse(row.ReleaseType),
        PublishedAt = row.PublishedAt,
        Changelog = row.Changelog,
        LoaderVersion = row.LoaderVersion,
        Files = [.. row.Files.Select(ToFile)],
    };

    private static ModpackFile ToFile(ModpackFileEntity row) => new()
    {
        Path = ModpackFile.NormalizePath(row.Path),
        DownloadUrl = row.DownloadUrl,
        Mirrors = row.Mirrors,
        Size = row.Size,
        Hashes = HashCodec.Decode(row.Hashes),
        IsArchive = row.IsArchive,
        Source = ModpackSource.Network,
        License = string.IsNullOrWhiteSpace(row.LicenseId)
            ? null
            : new ModpackLicense { Id = row.LicenseId },
        IsRequired = row.IsRequired,
    };

    private static ModpackLicense? License(string? id, string? name, string? url)
    {
        if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return new ModpackLicense
        {
            Id = string.IsNullOrWhiteSpace(id) ? "unspecified" : id,
            Name = name,
            Url = url,
        };
    }

    /// <summary>
    /// Escapes the wildcards a user can type, so a search for "100%" is a search for
    /// the literal string rather than a pattern that matches everything.
    /// </summary>
    private static string Escape(string term) => term
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);
}

internal static partial class NetworkLog
{
    [LoggerMessage(LogLevel.Debug, "Plano de {VersionId} montado com {Items} arquivo(s) e {Diagnostics} diagnóstico(s).")]
    public static partial void PlanBuilt(ILogger logger, string versionId, int items, int diagnostics);
}
