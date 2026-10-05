using Microsoft.AspNetCore.Mvc;
using RedeNerd.Application.Modpacks.Search;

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
public sealed class ModpacksController(SearchModpacksHandler search) : ControllerBase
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
}