using Microsoft.AspNetCore.Mvc;
using RedeNerd.Application.Modpacks.Search;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Launcher.Core.Domain.Manifest;
using RedeNerd.Launcher.Core.Application.Manifests;

namespace RedeNerd.Api.Controllers;

/// <summary>
/// Public catalogue surface for modpack discovery.
///
/// This controller is intentionally unauthenticated (D-05). Every action
/// delegates to the corresponding Application handler; no business logic
/// lives here. The global rate limiter (300 req/min per IP, D-19) applies
/// automatically via middleware.
/// </summary>
[ApiController]
[Route("api/modpacks")]
public sealed class ModpacksController(
    SearchModpacksHandler search,
    IModpackProviderRegistry registry,
    IProviderExecutor executor) : ControllerBase
{
    [HttpGet("search")]
    [ProducesResponseType<SearchModpacksResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SearchModpacksResponse>> SearchAsync(
        [FromQuery] string? query,
        [FromQuery] string[]? minecraftVersions,
        [FromQuery] string[]? loaders,
        [FromQuery] string[]? categories,
        [FromQuery] string? sort,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        [FromQuery] string[]? sources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);

        var request = new SearchModpacksRequest
        {
            Query = query,
            MinecraftVersions = minecraftVersions ?? [],
            Loaders = loaders ?? [],
            Categories = categories ?? [],
            Sort = sort ?? "relevance",
            Page = page ?? 0,
            PageSize = pageSize ?? 30,
            Sources = sources ?? [],
        };

        var response = await search.HandleAsync(request, cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Gets a modpack project by its external ID.
    /// </summary>
    /// <param name="modpackId">The external project ID (e.g., "my-modpack").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The modpack project if found; 404 otherwise.</returns>
    [HttpGet("{modpackId}")]
    [ProducesResponseType<ModpackProject>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ModpackProject>> GetModpackAsync(
        string modpackId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modpackId);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(executor);

        var providers = registry.GetEnabled();
        foreach (var provider in providers)
        {
            var outcome = await executor.ExecuteAsync(
                provider,
                ct => provider.GetProjectAsync(modpackId, ct),
                "get-project",
                cancellationToken).ConfigureAwait(false);

            if (outcome.Success && outcome.Value is not null)
            {
                return Ok(outcome.Value);
            }
        }

        return NotFound(new ProblemDetails
        {
            Title = "Modpack not found",
            Detail = $"Modpack with ID '{modpackId}' was not found in any enabled provider.",
            Status = StatusCodes.Status404NotFound,
        });
    }

    /// <summary>
    /// Gets all versions for a modpack project.
    /// </summary>
    /// <param name="modpackId">The external project ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of modpack versions; 404 if project not found.</returns>
    [HttpGet("{modpackId}/versions")]
    [ProducesResponseType<IReadOnlyList<ModpackVersion>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ModpackVersion>>> GetVersionsAsync(
        string modpackId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modpackId);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(executor);

        // First verify the project exists
        var projectExists = false;
        var allVersions = new List<ModpackVersion>();

        var providers = registry.GetEnabled();
        foreach (var provider in providers)
        {
            // Check if this provider has the project
            var projectOutcome = await executor.ExecuteAsync(
                provider,
                ct => provider.GetProjectAsync(modpackId, ct),
                "get-project",
                cancellationToken).ConfigureAwait(false);

            if (projectOutcome.Success && projectOutcome.Value is not null)
            {
                projectExists = true;

                // Get versions from this provider
                var versionsOutcome = await executor.ExecuteAsync(
                    provider,
                    ct => provider.GetVersionsAsync(modpackId, ct),
                    "get-versions",
                    cancellationToken).ConfigureAwait(false);

                if (versionsOutcome.Success && versionsOutcome.Value is not null)
                {
                    allVersions.AddRange(versionsOutcome.Value);
                }
            }
        }

        if (!projectExists)
        {
            return NotFound(new ProblemDetails
            {
                Title = "Modpack not found",
                Detail = $"Modpack with ID '{modpackId}' was not found in any enabled provider.",
                Status = StatusCodes.Status404NotFound,
            });
        }

        // Sort by published date descending (newest first)
        allVersions.Sort((a, b) =>
            (b.PublishedAt ?? DateTimeOffset.MinValue).CompareTo(a.PublishedAt ?? DateTimeOffset.MinValue));

        return Ok(allVersions);
    }

    /// <summary>
    /// Gets the manifest for a specific modpack version.
    /// </summary>
    /// <param name="modpackId">The external project ID.</param>
    /// <param name="versionId">The external version ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The LauncherManifest for the version; 404 if project or version not found.</returns>
    [HttpGet("{modpackId}/versions/{versionId}/manifest")]
    [ProducesResponseType<LauncherManifest>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LauncherManifest>> GetManifestAsync(
        string modpackId,
        string versionId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modpackId);
        ArgumentException.ThrowIfNullOrWhiteSpace(versionId);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(executor);

        // Find the project and version
        ModpackProject? project = null;
        ModpackVersion? version = null;
        IModpackProvider? foundProvider = null;

        var providers = registry.GetEnabled();
        foreach (var provider in providers)
        {
            var projectOutcome = await executor.ExecuteAsync(
                provider,
                ct => provider.GetProjectAsync(modpackId, ct),
                "get-project",
                cancellationToken).ConfigureAwait(false);

            if (projectOutcome.Success && projectOutcome.Value is not null)
            {
                project = projectOutcome.Value;
                foundProvider = provider;
                break;
            }
        }

        if (project is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "Modpack not found",
                Detail = $"Modpack with ID '{modpackId}' was not found in any enabled provider.",
                Status = StatusCodes.Status404NotFound,
            });
        }

        // Get the specific version from the same provider
        if (foundProvider is not null)
        {
            var versionOutcome = await executor.ExecuteAsync(
                foundProvider,
                ct => foundProvider.GetVersionAsync(modpackId, versionId, ct),
                "get-version",
                cancellationToken).ConfigureAwait(false);

            if (versionOutcome.Success && versionOutcome.Value is not null)
            {
                version = versionOutcome.Value;
            }
        }

        // If not found in the project's provider, search other providers
        if (version is null)
        {
            foreach (var provider in providers)
            {
                if (provider == foundProvider)
                {
                    continue;
                }

                var versionOutcome = await executor.ExecuteAsync(
                    provider,
                    ct => provider.GetVersionAsync(modpackId, versionId, ct),
                    "get-version",
                    cancellationToken).ConfigureAwait(false);

                if (versionOutcome.Success && versionOutcome.Value is not null)
                {
                    version = versionOutcome.Value;
                    break;
                }
            }
        }

        if (version is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "Version not found",
                Detail = $"Version '{versionId}' for modpack '{modpackId}' was not found.",
                Status = StatusCodes.Status404NotFound,
            });
        }

        // Convert to LauncherManifest using ManifestConversion
        var manifestService = new ManifestService();
        var manifest = ManifestConversion.ToLauncherManifest(version, project.Name, manifestService);

        return Ok(manifest);
    }
}