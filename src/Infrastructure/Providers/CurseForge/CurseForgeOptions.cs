using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.Providers.RateLimiting;
using RedeNerd.Infrastructure.Providers.Http;

namespace RedeNerd.Infrastructure.Providers.CurseForge;

public sealed class CurseForgeOptions
{
    public const string SectionName = "Providers:CurseForge";

    public string BaseUrl { get; set; } = "https://api.curseforge.com/v1/";

    /// <summary>Minecraft: the only game this launcher serves.</summary>
    public int GameId { get; set; } = 432;

    /// <summary>CurseForge's class id for modpacks, 4471.</summary>
    public int ModpackClassId { get; set; } = 4471;

    public string UserAgent { get; set; } = "RedeNerd/4.0 (+https://redenerd.example)";

    public int CacheTtlSeconds { get; set; } = 300;
}

/// <summary>
/// CurseForge, through the official v1 API.
///
/// The API key is read from the credential store on every call, inside Infrastructure,
/// and never leaves the server. That is not a style preference: a CurseForge key is a
/// per-account secret, and the moment it reaches a launcher or a browser it is a key
/// in someone else's logs. The launcher receives a <see cref="DownloadPlan"/> whose
/// URLs were minted here and never learns that a key exists (ARCHITECTURE.md §3.3).
///
/// Nothing here works around the key requirement. With no credential stored, the
/// provider reports itself as unconfigured and answers with empty results rather than
/// inventing a response, and every diagnostic says plainly that the integration was
/// never exercised against the live API.
/// </summary>
public sealed class CurseForgeProvider : IModpackProvider
{
    private readonly HttpClient http;
    private readonly IOptions<CurseForgeOptions> options;
    private readonly IProviderStateStore stateStore;
    private readonly IProviderCredentialReader credentials;
    private readonly ILogger<CurseForgeProvider> logger;

    public CurseForgeProvider(
        HttpClient http,
        IOptions<CurseForgeOptions> options,
        IProviderStateStore stateStore,
        IProviderCredentialReader credentials,
        ILogger<CurseForgeProvider> logger)
    {
        this.http = http;
        this.options = options;
        this.stateStore = stateStore;
        this.credentials = credentials;
        this.logger = logger;
    }

    public string Id => ModpackSources.CurseForgeId;

    public string DisplayName => "CurseForge";

    public bool IsEnabled => stateStore.IsEnabled(Id);

    public ProviderCapabilities Capabilities =>
        ProviderCapabilities.Search |
        ProviderCapabilities.Versions |
        ProviderCapabilities.Dependencies |
        ProviderCapabilities.DirectDownloadUrls |
        ProviderCapabilities.AuthoritativeHashes |
        ProviderCapabilities.Pagination;

    /// <summary>
    /// CurseForge documents a per-second ceiling per key rather than a per-minute one;
    /// 2400/minute is 40/second expressed in the same unit, which keeps the bucket
    /// arithmetic in one place without inventing a number the API never published.
    /// </summary>
    public ProviderRateLimit RateLimit { get; } = ProviderRateLimits.CurseForge;

    public async Task<ModpackSearchResult> SearchAsync(ModpackSearchRequest request, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return ModpackSearchResult.Empty;
        }

        if (await TryGetApiKeyAsync(cancellationToken).ConfigureAwait(false) is not { } apiKey)
        {
            return new ModpackSearchResult { Page = request.Page, PageSize = request.PageSize };
        }

        var path = BuildSearchPath(request);

        var response = await ProviderHttp.GetJsonAsync<CurseForgeResponse<List<CurseForgeMod>>>(
            http,
            Id,
            path,
            request => SignWith(apiKey, request),
            cancellationToken).ConfigureAwait(false);

        var mods = response?.Data;
        if (mods is null || mods.Count == 0)
        {
            return new ModpackSearchResult
            {
                Page = request.Page,
                PageSize = request.PageSize,
            };
        }

        var items = mods
            .Where(mod => mod.Id > 0)
            .Select(mod => new ModpackSearchItem
            {
                Project = MapMod(mod),
                MinecraftVersions = [],
                Loaders = [],
                UpdatedAt = mod.DateModified,
                DownloadCount = mod.DownloadCount,
                IconUrl = mod.Logo?.ThumbnailUrl ?? mod.Logo?.Url,
            })
            .ToArray();

        return new ModpackSearchResult
        {
            Items = items,
            // pageIndex is 1-based on this API, so the caller's 0-based page maps to
            // pageIndex = page + 1. Getting this wrong silently skips a page per
            // request, which reads as "some results are missing" rather than as a bug.
            TotalHits = response?.Pagination?.TotalCount ?? items.Length,
            Page = request.Page,
            PageSize = request.PageSize,
        };
    }

    public async Task<ModpackProject?> GetProjectAsync(string projectId, CancellationToken cancellationToken)
    {
        if (!IsEnabled || !TryParseId(projectId, out var id))
        {
            return null;
        }

        if (await TryGetApiKeyAsync(cancellationToken).ConfigureAwait(false) is not { } apiKey)
        {
            return null;
        }

        var response = await ProviderHttp.GetJsonAsync<CurseForgeResponse<CurseForgeMod>>(
            http,
            Id,
            $"mods/{id}",
            request => SignWith(apiKey, request),
            cancellationToken).ConfigureAwait(false);

        return response?.Data is null ? null : MapMod(response.Data);
    }

    public async Task<IReadOnlyList<ModpackVersion>> GetVersionsAsync(string projectId, CancellationToken cancellationToken)
    {
        var files = await GetFilesAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (files.Count == 0)
        {
            return [];
        }

        return [.. files
            .GroupBy(f => f.Id)
            .Select(g => MapFile(projectId, g.First()))
            .OrderByDescending(v => v.PublishedAt ?? DateTimeOffset.MinValue)];
    }

    public async Task<ModpackVersion?> GetVersionAsync(string projectId, string versionId, CancellationToken cancellationToken)
    {
        if (!TryParseId(versionId, out var fileId))
        {
            return null;
        }

        if (await TryGetApiKeyAsync(cancellationToken).ConfigureAwait(false) is not { } apiKey)
        {
            return null;
        }

        var response = await ProviderHttp.GetJsonAsync<CurseForgeResponse<CurseForgeFile>>(
            http,
            Id,
            $"mods/{projectId}/files/{fileId}",
            request => SignWith(apiKey, request),
            cancellationToken).ConfigureAwait(false);

        if (response?.Data is not { } file)
        {
            return null;
        }

        return MapFile(projectId, file);
    }

    public async Task<DependencyResolutionResult> ResolveDependenciesAsync(
        ModpackVersion version,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        var nodes = new List<ResolvedDependency>();
        var diagnostics = new List<DependencyDiagnostic>();
        var unresolved = new List<ModpackId>();

        foreach (var file in version.Files)
        {
            nodes.Add(new ResolvedDependency
            {
                ProjectId = version.ProjectId,
                VersionId = version.ExternalVersionId,
                VersionName = version.Name,
                FileId = file.Path,
                FileName = Path.GetFileName(file.Path),
                DownloadUrl = file.DownloadUrl,
                Hashes = file.Hashes,
                Size = file.Size,
                Source = ModpackSource.CurseForge,
            });
        }

        foreach (var dependency in version.Dependencies)
        {
            if (dependency.Kind is DependencyKind.Embedded or DependencyKind.Optional or DependencyKind.Tool)
            {
                continue;
            }

            // Only incompatibility edges are actionable without another API call; a
            // mod id on its own says nothing about which version satisfies it, and
            // inventing one here would produce a graph that disagrees with CurseForge.
            if (dependency.Kind == DependencyKind.Incompatible)
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Info,
                    Message = $"Esta versão é marcada como incompatível com {dependency.DisplayName ?? dependency.ProjectId.ExternalId}.",
                    Subject = version.Name,
                    Remedy = dependency.IncompatibilityReason,
                    ProjectId = version.ProjectId,
                });
            }
        }

        if (nodes.Count == 0)
        {
            diagnostics.Add(new DependencyDiagnostic
            {
                Severity = DependencyDiagnosticSeverity.Warning,
                Message = "Esta versão do modpack não possui arquivos no CurseForge.",
                Subject = version.Name,
                Remedy = "O projeto pode ter removido os arquivos desta versão.",
                ProjectId = version.ProjectId,
            });
        }

        return new DependencyResolutionResult
        {
            Success = !diagnostics.Any(static d => d.Severity == DependencyDiagnosticSeverity.Error),
            Graph = new DependencyGraph { Nodes = nodes },
            Diagnostics = diagnostics,
            Unresolved = unresolved,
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
            if (string.IsNullOrWhiteSpace(file.DownloadUrl))
            {
                // The URL is minted server-side from the key. Its absence means the file
                // was fetched without one, and failing loudly beats handing the
                // download engine a plan it cannot execute.
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"O arquivo {file.Path} veio sem URL de download; a chave do CurseForge pode estar ausente.",
                    Subject = version.Name,
                    Remedy = "Cadastre a chave em /api/providers/curseforge/credentials.",
                    ProjectId = version.ProjectId,
                });

                continue;
            }

            if (!seen.Add(file.Path))
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"O caminho {file.Path} aparece duas vezes no plano.",
                    Subject = version.Name,
                    Remedy = "Reconsulte a versão; o payload do provider está inconsistente.",
                    ProjectId = version.ProjectId,
                });

                continue;
            }

            items.Add(new DownloadItem
            {
                Path = file.Path,
                Url = file.DownloadUrl,
                Size = file.Size,
                Hashes = file.Hashes,
                IsArchive = file.IsArchive,
                Priority = DownloadPriority.Interactive,
                Source = ModpackSource.CurseForge,
                License = file.License,
                VerificationPolicy = file.Hashes.Any(static h => h.IsAuthoritative)
                    ? FileVerificationPolicy.Enforce
                    : FileVerificationPolicy.Warn,
            });
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            CurseForgeLog.PlanBuilt(logger, version.ExternalVersionId, items.Count, diagnostics.Count);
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

    /// <summary>
    /// The list of files behind a project.
    ///
    /// CurseForge's file list is per mod, not per version: a "version" here is a file,
    /// which is why <see cref="GetVersionsAsync"/> maps each one. Calling it with no
    /// credential is a no-op rather than a 401 storm.
    /// </summary>
    private async Task<IReadOnlyList<CurseForgeFile>> GetFilesAsync(string projectId, CancellationToken cancellationToken)
    {
        if (!IsEnabled || !TryParseId(projectId, out var id))
        {
            return [];
        }

        if (await TryGetApiKeyAsync(cancellationToken).ConfigureAwait(false) is not { } apiKey)
        {
            return [];
        }

        var response = await ProviderHttp.GetJsonAsync<CurseForgeResponse<List<CurseForgeFile>>>(
            http,
            Id,
            $"mods/{id}/files",
            request => SignWith(apiKey, request),
            cancellationToken).ConfigureAwait(false);

        return response?.Data ?? [];
    }

    /// <summary>
    /// Reads the key for this call, or returns null when none is stored.
    ///
    /// An uncredentialed deployment gets an empty result and a clear log line instead
    /// of a wall of 401s: a missing key is a configuration state, and reporting it as
    /// a provider outage would send whoever is on call to the wrong system.
    ///
    /// The value is used for exactly one request and is not cached anywhere. It lives
    /// in a local for the length of the call and then it is garbage, which is the whole
    /// point of the boundary in ARCHITECTURE.md §3.3.
    /// </summary>
    private async Task<string?> TryGetApiKeyAsync(CancellationToken cancellationToken)
    {
        var key = await credentials.GetApiKeyAsync(Id, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
        {
            Log.NoCredential(logger, Id);
            return null;
        }

        return key;
    }

    private void SignWith(string apiKey, HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        ProviderHttp.ApplyUserAgent(request, options.Value.UserAgent);
    }

    private string BuildSearchPath(ModpackSearchRequest request)
    {
        var page = Math.Max(0, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 50);
        var gameId = options.Value.GameId;

        var query = new List<string>
        {
            $"gameId={gameId}",
            // The class filter is what makes this a modpack search. Without it the
            // endpoint returns every one of Minecraft's millions of mods.
            $"classId={options.Value.ModpackClassId}",
            $"pageSize={pageSize}",
            $"pageIndex={page + 1}",
        };

        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            query.Add($"searchFilter={Uri.EscapeDataString(request.Query)}");
        }

        var index = request.SortOrder switch
        {
            ModpackSortOrder.Popularity => 2,
            ModpackSortOrder.RecentlyUpdated => 6,
            ModpackSortOrder.NameAscending => 7,
            _ => 6,
        };

        query.Add($"index={index}");

        // Minecraft version and loader filters, as the documented comma-separated
        // lists. An empty value would be sent as an empty filter, which this API reads
        // as "no filter" — so they are only added when the caller actually asked.
        if (request.MinecraftVersions.Count > 0)
        {
            query.Add($"gameVersion={Uri.EscapeDataString(string.Join(',', request.MinecraftVersions))}");
        }

        var loaders = request.Loaders
            .Where(static l => l != ModpackLoader.Unknown)
            .Select(static l => l.ToApiString())
            .ToArray();

        if (loaders.Length > 0)
        {
            query.Add($"modLoaderType={Uri.EscapeDataString(string.Join(',', loaders))}");
        }

        return $"mods/search?{string.Join('&', query)}";
    }

    private static ModpackProject MapMod(CurseForgeMod mod) => new()
    {
        Id = Identity(mod.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        Name = mod.Name,
        Slug = mod.Slug,
        Description = mod.Summary,
        Authors = [.. mod.Authors.Where(a => !string.IsNullOrWhiteSpace(a.Name)).Select(a => new ModpackAuthor { Name = a.Name, Url = a.Url })],
        IconUrl = mod.Logo?.ThumbnailUrl ?? mod.Logo?.Url,
        License = mod.License is null
            ? null
            : new ModpackLicense { Id = mod.License.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = mod.License.Name, Url = mod.License.Url },
        Categories = [.. mod.Classes.Select(c => new ModpackCategory { Id = c.Slug ?? c.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = c.Name })],
        DownloadCount = mod.DownloadCount,
        UpdatedAt = mod.DateModified,
        SourceUrl = mod.Links?.WebsiteUrl ?? $"https://www.curseforge.com/minecraft/mc-mods/{mod.Slug}",
        WebsiteUrl = mod.Links?.WebsiteUrl,
    };

    private static ModpackVersion MapFile(string projectId, CurseForgeFile file)
    {
        var name = string.IsNullOrWhiteSpace(file.DisplayName) ? file.FileName ?? file.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : file.DisplayName;

        var dependencies = new List<ModpackDependency>();
        foreach (var dependency in file.Dependencies)
        {
            if (dependency.RelationType is 1 or 2 or 3)
            {
                continue;
            }

            dependencies.Add(MapDependency(dependency, name));
        }

        return new ModpackVersion
        {
            ProjectId = Identity(projectId),
            ExternalVersionId = file.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Name = name,
            MinecraftVersions = file.GameVersions,
            Loaders = [],
            ReleaseType = MapReleaseType(file.ReleaseType),
            PublishedAt = file.FileDate,
            Files =
            [
                new ModpackFile
                {
                    Path = ModpackFile.NormalizePath(file.FileName ?? name),
                    DownloadUrl = file.DownloadUrl,
                    Size = file.FileLength,
                    Hashes = MapHashes(file.Hashes),
                    IsArchive = (file.FileName ?? string.Empty).EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
                    Source = ModpackSource.CurseForge,
                },
            ],
            Dependencies = dependencies,
        };
    }

    private static ModpackDependency MapDependency(CurseForgeFileDependency dependency, string subject)
    {
        var kind = dependency.RelationType switch
        {
            1 => DependencyKind.Embedded,
            2 => DependencyKind.Optional,
            3 => DependencyKind.Tool,
            4 => DependencyKind.Incompatible,
            5 => DependencyKind.Required,
            _ => DependencyKind.Required,
        };

        return new ModpackDependency
        {
            ProjectId = Identity(dependency.ModId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Kind = kind,
            DisplayName = subject,
        };
    }

    private static List<FileHash> MapHashes(IReadOnlyList<CurseForgeHash> hashes)
    {
        var mapped = new List<FileHash>(hashes.Count);

        foreach (var hash in hashes)
        {
            // Authoritative, because these are the digests CurseForge published with the
            // file and the installer checks the download against them. The strongest one
            // present wins downstream; SHA-1 alone is still an assertion worth keeping.
            if (FileHash.TryCreate(MapAlgorithm(hash.Algo), hash.Value, isAuthoritative: true, out var parsed) && parsed is not null)
            {
                mapped.Add(parsed);
            }
        }

        return mapped;
    }

    private static HashAlgorithmKind MapAlgorithm(int algo) => algo switch
    {
        1 => HashAlgorithmKind.Sha1,
        2 => HashAlgorithmKind.Md5,
        3 => HashAlgorithmKind.Sha256,
        4 => HashAlgorithmKind.Sha512,
        _ => HashAlgorithmKind.Unknown,
    };

    private static ReleaseType MapReleaseType(int releaseType) => releaseType switch
    {
        1 => ReleaseType.Release,
        2 => ReleaseType.Beta,
        3 => ReleaseType.Alpha,
        _ => ReleaseType.Unknown,
    };

    private static bool TryParseId(string? value, out int id) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out id);

    internal static ModpackId Identity(string externalId) =>
        ModpackId.Create(ModpackSource.CurseForge, externalId, ModpackSources.CurseForgeId);
}

internal static partial class CurseForgeLog
{
    [LoggerMessage(LogLevel.Debug, "Plano CurseForge de {VersionId} montado com {Items} arquivo(s) e {Diagnostics} diagnóstico(s).")]
    public static partial void PlanBuilt(ILogger logger, string versionId, int items, int diagnostics);

    // Logged whenever the provider is called with no key stored. Warning rather than
    // Debug because it means "this integration is dark": a deployment that believes
    // CurseForge works is worse off than one that knows it does not.
    [LoggerMessage(LogLevel.Warning, "CurseForge chamado sem credencial configurada; o provider permanece não verificado contra a API real.")]
    public static partial void NoCredential(ILogger logger);
}
