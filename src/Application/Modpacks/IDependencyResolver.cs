using System;
using System.Threading;
using System.Threading.Tasks;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Resolves a modpack's dependency graph.
///
/// The resolver takes a root modpack version and walks its declared dependencies,
/// fetching each transitive dependency from the provider registry. It handles
/// required/optional/conflict edges, version constraints, and detects cycles.
///
/// Rules:
/// - Required edges must resolve; failure = error.
/// - Optional edges that fail = warning, the graph continues without them.
/// - Incompatible edges = error if both mods end up in the graph.
/// - Version constraints (min/max, MC version, loader) must be satisfied.
/// - The resolver selects the highest compatible version for each dependency.
/// - Cycles are detected and reported as errors.
/// </summary>
public interface IDependencyResolver
{
    /// <summary>
    /// Resolves the full dependency graph for a modpack version.
    /// </summary>
    /// <param name="version">The root modpack version to resolve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The resolution result with graph, diagnostics, and any unresolved nodes.</returns>
    Task<DependencyResolutionResult> ResolveAsync(
        ModpackVersion version,
        CancellationToken cancellationToken = default);
}