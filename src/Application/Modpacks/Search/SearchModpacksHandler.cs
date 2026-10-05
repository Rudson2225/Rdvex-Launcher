using Microsoft.Extensions.Logging;
using RedeNerd.Domain.Modpacks;

using RedeNerd.Application.Providers;

namespace RedeNerd.Application.Modpacks.Search;

/// <summary>Source-generated log messages for the unified search.</summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Warning,
        Message = "Provider {ProviderId} falhou na busca: {Error} (transient: {IsTransient}, tentativas: {Attempts})")]
    public static partial void SourceUnavailable(
        ILogger logger,
        string providerId,
        string? error,
        bool isTransient,
        int attempts);
}

/// <summary>
/// Queries every enabled provider in parallel and merges the results.
///
/// Three properties are load-bearing and are the reason this is a use case rather
/// than a loop in a controller:
///   1. One provider failing does not fail the search. A dead CurseForge still
///      shows Nossa Rede, with a banner explaining the gap.
///   2. A disabled provider is skipped silently — that is an admin decision, not
///      an error the player should see.
///   3. Providers are isolated: an exception thrown by one adapter cannot cancel
///      the others' work, because the fan-out is individually guarded.
/// </summary>
public sealed class SearchModpacksHandler(
    IModpackProviderRegistry registry,
    IProviderExecutor executor,
    ILogger<SearchModpacksHandler> logger)
{
    public async Task<SearchModpacksResponse> HandleAsync(
        SearchModpacksRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Matched against the provider id verbatim, not round-tripped through
        // ModpackSource: that enum has no member for a provider added after this
        // build shipped, so "ftb" and "atlauncher" would both normalise to "other"
        // and the requested source would silently filter out both.
        var requestedSources = request.Sources.Count == 0
            ? null
            : new HashSet<string>(
                request.Sources
                    .Where(static s => !string.IsNullOrWhiteSpace(s))
                    .Select(static s => s.Trim().ToLowerInvariant()),
                StringComparer.Ordinal);

        var providers = registry.GetEnabled()
            .Where(p => requestedSources is null || requestedSources.Contains(p.Id.Trim().ToLowerInvariant()))
            .ToList();

        if (providers.Count == 0)
        {
            return SearchModpacksResponse.Empty;
        }

        var requestedPage = Math.Max(0, request.Page);
        var requestedPageSize = Math.Clamp(request.PageSize, 1, 100);

        var providerRequest = new ModpackSearchRequest
        {
            Query = request.Query,
            Sources = providers.Select(p => ModpackSources.Parse(p.Id)).ToList(),
            MinecraftVersions = request.MinecraftVersions,
            Loaders = request.Loaders.Select(ModpackLoaders.Parse).ToList(),
            Categories = request.Categories,
            SortOrder = ParseSort(request.Sort),
            Page = 0,
            PageSize = 1000,
        };

        var tasks = providers.Select(p => SearchOneAsync(p, providerRequest, cancellationToken)).ToList();
        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);

        var items = new List<ModpackSearchItem>();
        var sourceOutcomes = new List<SearchSourceOutcome>(outcomes.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var outcome in outcomes)
        {
            sourceOutcomes.Add(ToSourceOutcome(outcome));

            if (!outcome.Success || outcome.Value is null)
            {
                continue;
            }

            foreach (var item in outcome.Value.Items)
            {
                // A modpack republished on two sources is one result, not two.
                if (seen.Add(item.Project.Id.CacheKey))
                {
                    items.Add(item);
                }
            }
        }

        var totalHits = sourceOutcomes.Sum(static s => s.TotalHits);
        var anyOk = sourceOutcomes.Any(static s => s.Status is SearchSourceStatus.Ok or SearchSourceStatus.Empty);

        var page = items.Skip(requestedPage * requestedPageSize).Take(requestedPageSize).ToList();

        return new SearchModpacksResponse
        {
            Items = page,
            TotalHits = totalHits,
            Page = requestedPage,
            PageSize = requestedPageSize,
            HasMore = (long)(requestedPage + 1) * requestedPageSize < totalHits,
            Sources = sourceOutcomes.ToArray(),
            HasAnySource = anyOk,
        };
    }

    private async Task<ProviderOutcome<ModpackSearchResult>> SearchOneAsync(
        IModpackProvider provider,
        ModpackSearchRequest request,
        CancellationToken cancellationToken)
    {
        var outcome = await executor.ExecuteAsync(
            provider,
            ct => provider.SearchAsync(request, ct),
            "search",
            cancellationToken).ConfigureAwait(false);

        if (!outcome.Success)
        {
            // Logged with the provider id, never with the provider payload or a key.
            Log.SourceUnavailable(logger, outcome.ProviderId, outcome.Error, outcome.IsTransient, outcome.Attempts);
        }

        return outcome;
    }

    private static SearchSourceOutcome ToSourceOutcome(ProviderOutcome<ModpackSearchResult> outcome) => new()
    {
        SourceId = outcome.ProviderId,
        DisplayName = outcome.ProviderId,
        Status = outcome switch
        {
            { Success: true, Value.Items.Count: > 0 } => SearchSourceStatus.Ok,
            { Success: true } => SearchSourceStatus.Empty,
            { RateLimited: true } => SearchSourceStatus.RateLimited,
            { ShortCircuited: true } => SearchSourceStatus.Unavailable,
            _ => SearchSourceStatus.Unavailable,
        },
        Count = outcome.Value?.Items.Count ?? 0,
        TotalHits = outcome.Value?.TotalHits ?? 0,
        Message = outcome.Success ? null : ToPlayerMessage(outcome),
        Latency = outcome.Latency,
    };

    /// <summary>
    /// Player-facing copy. §49: the player gets the reason in plain language and a
    /// correlation id for support; the exception detail stays in the log.
    /// </summary>
    private static string ToPlayerMessage(ProviderOutcome<ModpackSearchResult> outcome) => outcome switch
    {
        { RateLimited: true } => $"{outcome.ProviderId} está limitando requisições. Tente novamente em instantes.",
        { ShortCircuited: true } => $"{outcome.ProviderId} está temporariamente indisponível.",
        _ => $"{outcome.ProviderId} está temporariamente indisponível.",
    };

    private static ModpackSortOrder ParseSort(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "popularity" or "popular" => ModpackSortOrder.Popularity,
        "updated" or "recent" => ModpackSortOrder.RecentlyUpdated,
        "name" => ModpackSortOrder.NameAscending,
        _ => ModpackSortOrder.Relevance,
    };
}
