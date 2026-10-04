using RedeNerd.Domain.Modpacks;

namespace RedeNerd.ProviderContractTests;

/// <summary>
/// A provider that is correct by construction, used as the subject of
/// <see cref="ModpackProviderContract"/>.
///
/// The contract suite needs a provider to run against, and the first real
/// provider is not written yet. This is that subject: it holds a fixed
/// in-memory catalogue and emits the canonical shapes the contract requires,
/// which keeps the contract honest (it is executed, not merely compiled) and
/// doubles as the worked example a provider author copies.
///
/// It is a test fixture. It is not registered in any composition root and is not
/// reachable from the API, the launcher or the admin panel.
/// </summary>
internal sealed class ReferenceProvider : IModpackProvider
{
    private const string SourceId = "reference";

    private static readonly ModpackSource Source = ModpackSources.Parse(SourceId);

    private static readonly ModpackLicense Mit = new() { Id = "MIT", Name = "MIT License", Url = "https://opensource.org/license/mit" };

    private static readonly ModpackLicense Proprietary = new() { Id = "All-Rights-Reserved", Name = "Todos os direitos reservados" };

    private readonly IReadOnlyList<ModpackProject> _projects;
    private readonly Dictionary<string, IReadOnlyList<ModpackVersion>> _versions;

    public ReferenceProvider()
    {
        var first = BuildProject("pack-one", "All The Mods 9");
        var second = BuildProject("pack-two", "Better Minecraft");

        _projects = [first, second];
        _versions = new Dictionary<string, IReadOnlyList<ModpackVersion>>(StringComparer.Ordinal)
        {
            [first.Id.ExternalId] = [BuildVersion(first, "1.0.0", ReleaseType.Release), BuildVersion(first, "1.1.0", ReleaseType.Beta)],
            [second.Id.ExternalId] = [BuildVersion(second, "0.9.0", ReleaseType.Release)],
        };
    }

    public string Id => SourceId;

    public string DisplayName => "Fonte de Referência";

    public bool IsEnabled => true;

    public ProviderCapabilities Capabilities =>
        ProviderCapabilities.Search |
        ProviderCapabilities.Versions |
        ProviderCapabilities.Dependencies |
        ProviderCapabilities.DirectDownloadUrls |
        ProviderCapabilities.AuthoritativeHashes |
        ProviderCapabilities.SignedManifests |
        ProviderCapabilities.RateLimitHeaders |
        ProviderCapabilities.Pagination;

    public ProviderRateLimit RateLimit { get; } = new()
    {
        RequestsPerMinute = 60,
        BurstCapacity = 10,
        RetryAfterHeader = "Retry-After",
        RequestsRemainingHeader = "X-RateLimit-Remaining",
        RequestsLimitHeader = "X-RateLimit-Limit",
    };

    public Task<ModpackSearchResult> SearchAsync(ModpackSearchRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var matches = _projects
            .Where(p => Matches(p, request))
            .ToList();

        var items = matches
            .Skip(request.Offset)
            .Take(request.PageSize)
            .Select(p => new ModpackSearchItem
            {
                Project = p,
                LatestVersionId = _versions[p.Id.ExternalId].First().ExternalVersionId,
                LatestVersionName = _versions[p.Id.ExternalId].First().Name,
                MinecraftVersions = p.MinecraftVersions,
                Loaders = p.Loaders,
                UpdatedAt = p.UpdatedAt,
                DownloadCount = p.DownloadCount,
                IconUrl = p.IconUrl,
            })
            .ToList();

        return Task.FromResult(new ModpackSearchResult
        {
            Items = items,
            TotalHits = matches.Count,
            Page = request.Page,
            PageSize = request.PageSize,
        });
    }

    public Task<ModpackProject?> GetProjectAsync(string projectId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_projects.FirstOrDefault(p => p.Id.ExternalId == projectId));
    }

    public Task<IReadOnlyList<ModpackVersion>> GetVersionsAsync(string projectId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(
            _versions.TryGetValue(projectId, out var versions) ? versions : (IReadOnlyList<ModpackVersion>)[]);
    }

    public Task<ModpackVersion?> GetVersionAsync(string projectId, string versionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(
            _versions.TryGetValue(projectId, out var versions)
                ? versions.FirstOrDefault(v => v.ExternalVersionId == versionId)
                : null);
    }

    public Task<DependencyResolutionResult> ResolveDependenciesAsync(ModpackVersion version, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var required = version.Dependencies.Where(static d => d.Kind == DependencyKind.Required).ToList();
        var nodes = new List<ResolvedDependency>();

        foreach (var dependency in required)
        {
            if (!_versions.TryGetValue(dependency.ProjectId.ExternalId, out var candidates))
            {
                return Task.FromResult(DependencyResolutionResult.Failed(
                [
                    new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = $"A dependência obrigatória {dependency.ProjectId} não foi encontrada em {DisplayName}.",
                        Subject = dependency.ProjectId.ToString(),
                        Required = dependency.VersionRange,
                        ProjectId = dependency.ProjectId,
                        Remedy = "Verifique se o mod foi removido ou renomeado na fonte.",
                    },
                ]));
            }

            var chosen = candidates[0];
            nodes.Add(new ResolvedDependency
            {
                ProjectId = chosen.ProjectId,
                VersionId = chosen.ExternalVersionId,
                VersionName = chosen.Name,
                FileName = $"{chosen.ProjectId.ExternalId}-{chosen.ExternalVersionId}.jar",
                DownloadUrl = chosen.Files.FirstOrDefault()?.DownloadUrl,
                Hashes = chosen.Files.SelectMany(static f => f.Hashes).ToList(),
                Size = chosen.TotalSize,
                Source = Source,
            });
        }

        var graph = new DependencyGraph
        {
            Nodes = nodes,
            Edges = required.Select(d => (d.ProjectId, version.ProjectId)).ToList(),
        };

        return Task.FromResult(new DependencyResolutionResult
        {
            Success = true,
            Graph = graph,
            Unresolved = [],
        });
    }

    public Task<DownloadPlan> CreateDownloadPlanAsync(ModpackVersion version, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var items = new List<DownloadItem>();

        foreach (var file in version.Files)
        {
            items.Add(new DownloadItem
            {
                Path = file.Path,
                Url = file.DownloadUrl ?? $"https://cdn.example.invalid/{version.ProjectId.ExternalId}/{version.ExternalVersionId}/{Path.GetFileName(file.Path)}",
                Size = file.Size,
                Hashes = file.Hashes,
                Source = Source,
                License = file.License,
                // Network content is signed, so it is never installed on a warning.
                VerificationPolicy = FileVerificationPolicy.EnforceSigned,
            });
        }

        return Task.FromResult(new DownloadPlan
        {
            ProjectId = version.ProjectId,
            VersionId = version.ExternalVersionId,
            VersionName = version.Name,
            Items = items,
        });
    }

    private static bool Matches(ModpackProject project, ModpackSearchRequest request)
    {
        if (request.Loaders.Count > 0 && !project.Loaders.Any(request.Loaders.Contains))
        {
            return false;
        }

        if (request.MinecraftVersions.Count > 0 &&
            !project.MinecraftVersions.Any(request.MinecraftVersions.Contains))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(request.Query)
            || project.Name.Contains(request.Query, StringComparison.OrdinalIgnoreCase)
            || (project.Description?.Contains(request.Query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static ModpackProject BuildProject(string externalId, string name) => new()
    {
        Id = ModpackId.Create(Source, externalId, SourceId),
        Name = name,
        Slug = externalId,
        Description = $"{name} — pacote de exemplo usado pelos testes de contrato.",
        Authors = [new ModpackAuthor { Name = "Rede Nerd", Url = "https://redenerd.example.invalid" }],
        IconUrl = $"https://cdn.example.invalid/{externalId}/icon.png",
        License = Proprietary,
        MinecraftVersions = ["1.21.1", "1.20.1"],
        Loaders = [ModpackLoader.Fabric, ModpackLoader.NeoForge],
        WebsiteUrl = "https://example.invalid/packs",
        SourceUrl = $"https://example.invalid/packs/{externalId}",
        Categories = [new ModpackCategory { Id = "adventure", Name = "Adventure" }],
        DownloadCount = 1234,
        UpdatedAt = DateTimeOffset.UnixEpoch,
    };

    private static ModpackVersion BuildVersion(ModpackProject project, string versionId, ReleaseType releaseType)
    {
        var hash = new string('a', FileHash.ExpectedHexLength(HashAlgorithmKind.Sha256));

        return new ModpackVersion
        {
            ProjectId = project.Id,
            ExternalVersionId = versionId,
            Name = $"{project.Name} {versionId}",
            MinecraftVersions = project.MinecraftVersions,
            Loaders = project.Loaders,
            ReleaseType = releaseType,
            PublishedAt = DateTimeOffset.UnixEpoch,
            Files =
            [
                new ModpackFile
                {
                    Path = $"mods/{project.Id.ExternalId}-{versionId}.jar",
                    DownloadUrl = $"https://cdn.example.invalid/{project.Id.ExternalId}/{versionId}/{project.Id.ExternalId}-{versionId}.jar",
                    Size = 1024,
                    Hashes = [FileHash.FromProvider(HashAlgorithmKind.Sha256, hash)],
                    License = Mit,
                    Source = Source,
                },
            ],
        };
    }
}
