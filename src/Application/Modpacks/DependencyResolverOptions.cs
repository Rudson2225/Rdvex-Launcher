using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Options for dependency resolution.
/// </summary>
public sealed class DependencyResolverOptions
{
    /// <summary>Maximum depth of the dependency graph to prevent runaway traversal.</summary>
    public int MaxDepth { get; init; } = 50;

    /// <summary>Maximum number of nodes in the graph to prevent pathological graphs.</summary>
    public int MaxNodes { get; init; } = 500;

    /// <summary>Whether to include optional dependencies in the graph.</summary>
    public bool IncludeOptional { get; init; } = true;
}

public sealed class DependencyResolver : IDependencyResolver
{
    private readonly IModpackProviderRegistry _registry;
    private readonly DependencyResolverOptions _options;

    public DependencyResolver(
        IModpackProviderRegistry registry,
        Microsoft.Extensions.Options.IOptions<DependencyResolverOptions>? options = null)
    {
        _registry = registry;
        _options = options?.Value ?? new DependencyResolverOptions();
    }

    public async Task<DependencyResolutionResult> ResolveAsync(
        ModpackVersion version,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(version);

        var diagnostics = new List<DependencyDiagnostic>();
        var graph = new Dictionary<ModpackId, ResolvedNode>();
        var queue = new Queue<ResolutionContext>();
        var visited = new HashSet<ModpackId>();

        // Track version requirements per modpack for conflict detection
        var versionRequirements = new Dictionary<ModpackId, List<VersionRequirement>>();

        // Start with root
        queue.Enqueue(new ResolutionContext
        {
            Version = version,
            Depth = 0,
            RequiredBy = null,
            Kind = DependencyKind.Required
        });

        graph[version.ProjectId] = new ResolvedNode
        {
            ProjectId = version.ProjectId,
            VersionId = version.ExternalVersionId,
            VersionName = version.Name,
            Files = version.Files,
            Dependencies = version.Dependencies,
            MinecraftVersions = version.MinecraftVersions,
            Loaders = version.Loaders,
            LoaderVersion = version.LoaderVersion
        };

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (graph.Count >= _options.MaxNodes)
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"O grafo de dependências excedeu o limite de {_options.MaxNodes} nós.",
                    Subject = version.Name,
                    Remedy = "O modpack tem dependências demais ou um ciclo não detectado.",
                    ProjectId = version.ProjectId
                });
                return DependencyResolutionResult.Failed(diagnostics);
            }

            var ctx = queue.Dequeue();

            if (ctx.Depth >= _options.MaxDepth)
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"Profundidade máxima de dependências ({_options.MaxDepth}) excedida.",
                    Subject = ctx.Version?.Name ?? "desconhecido",
                    Remedy = "Há um ciclo de dependências ou cadeia muito longa.",
                    ProjectId = ctx.Version?.ProjectId
                });
                continue;
            }

            if (ctx.Version?.Dependencies is null || ctx.Version.Dependencies.Count == 0)
            {
                continue;
            }

            foreach (var dep in ctx.Version.Dependencies)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Track version requirement for conflict detection
                if (!versionRequirements.TryGetValue(dep.ProjectId, out var reqs))
                {
                    reqs = [];
                    versionRequirements[dep.ProjectId] = reqs;
                }
                reqs.Add(new VersionRequirement
                {
                    VersionRange = dep.VersionRange,
                    RequiredBy = ctx.Version.ProjectId,
                    Kind = ctx.Kind,
                    MinecraftVersions = dep.MinecraftVersions.Count > 0 ? dep.MinecraftVersions : ctx.Version.MinecraftVersions,
                    Loaders = dep.Loaders.Count > 0 ? dep.Loaders : ctx.Version.Loaders
                });

                // Check for incompatibility
                if (dep.Kind == DependencyKind.Incompatible)
                {
                    if (graph.ContainsKey(dep.ProjectId))
                    {
                        diagnostics.Add(new DependencyDiagnostic
                        {
                            Severity = DependencyDiagnosticSeverity.Error,
                            Message = $"Incompatibilidade detectada: {ctx.Version.Name} declara incompatibilidade com {dep.ProjectId.ExternalId}, mas este já está no grafo.",
                            Subject = ctx.Version.Name,
                            Required = dep.IncompatibilityReason,
                            ProjectId = dep.ProjectId
                        });
                    }
                    continue;
                }

                // Skip optional if not included
                if (dep.Kind == DependencyKind.Optional && !_options.IncludeOptional)
                {
                    diagnostics.Add(new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Info,
                        Message = $"Dependência opcional ignorada: {dep.ProjectId.ExternalId}",
                        Subject = ctx.Version.Name,
                        ProjectId = dep.ProjectId
                    });
                    continue;
                }

                // Check if already visited (cycle detection)
                if (visited.Contains(dep.ProjectId))
                {
                    diagnostics.Add(new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = $"Ciclo de dependência detectado: {ctx.Version.Name} → {dep.ProjectId.ExternalId}",
                        Subject = ctx.Version.Name,
                        Remedy = "O modpack referencia a si mesmo indiretamente.",
                        ProjectId = dep.ProjectId
                    });
                    continue;
                }

                // Find the best matching version for this dependency
                var resolved = await ResolveDependencyAsync(dep, ctx, cancellationToken);
                if (resolved is null)
                {
                    if (dep.Kind == DependencyKind.Required)
                    {
                        diagnostics.Add(new DependencyDiagnostic
                        {
                            Severity = DependencyDiagnosticSeverity.Error,
                            Message = $"Dependência obrigatória não resolvida: {dep.ProjectId.ExternalId} {(string.IsNullOrWhiteSpace(dep.VersionRange) ? "" : $"(requer {dep.VersionRange})")}",
                            Subject = ctx.Version.Name,
                            Required = dep.VersionRange,
                            Remedy = "Verifique se o modpack está disponível no catálogo.",
                            ProjectId = dep.ProjectId
                        });
                    }
                    else
                    {
                        diagnostics.Add(new DependencyDiagnostic
                        {
                            Severity = DependencyDiagnosticSeverity.Warning,
                            Message = $"Dependência opcional não encontrada: {dep.ProjectId.ExternalId}",
                            Subject = ctx.Version.Name,
                            ProjectId = dep.ProjectId
                        });
                    }
                    continue;
                }

                // Check version constraint
                if (!string.IsNullOrWhiteSpace(dep.VersionRange) &&
                    !VersionSatisfiesRange(resolved.ExternalVersionId, dep.VersionRange))
                {
                    diagnostics.Add(new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = $"Versão {resolved.ExternalVersionId} de {dep.ProjectId.ExternalId} não satisfaz o requisito {dep.VersionRange}.",
                        Subject = ctx.Version.Name,
                        Required = dep.VersionRange,
                        Found = resolved.ExternalVersionId,
                        Remedy = "Atualize o modpack para uma versão compatível.",
                        ProjectId = dep.ProjectId
                    });
                    continue;
                }

                // Check Minecraft version compatibility
                if (!IsMinecraftCompatible(resolved, dep, ctx))
                {
                    diagnostics.Add(new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = $"Versão {resolved.ExternalVersionId} de {dep.ProjectId.ExternalId} não é compatível com a versão do Minecraft requerida.",
                        Subject = ctx.Version.Name,
                        Remedy = "Escolha uma versão do modpack compatível com a versão do Minecraft do modpack pai.",
                        ProjectId = dep.ProjectId
                    });
                    continue;
                }

                // Check loader compatibility
                if (!IsLoaderCompatible(resolved, dep, ctx))
                {
                    diagnostics.Add(new DependencyDiagnostic
                    {
                        Severity = DependencyDiagnosticSeverity.Error,
                        Message = $"Versão {resolved.ExternalVersionId} de {dep.ProjectId.ExternalId} usa loader {string.Join(", ", resolved.Loaders)} mas o modpack pai requer {string.Join(", ", ctx.Version.Loaders)}.",
                        Subject = ctx.Version.Name,
                        Remedy = "Escolha uma versão do modpack com o loader correto.",
                        ProjectId = dep.ProjectId
                    });
                    continue;
                }

                // Add to graph
                var depNode = new ResolvedNode
                {
                    ProjectId = dep.ProjectId,
                    VersionId = resolved.ExternalVersionId,
                    VersionName = resolved.Name,
                    Files = resolved.Files,
                    Dependencies = resolved.Dependencies,
                    MinecraftVersions = resolved.MinecraftVersions,
                    Loaders = resolved.Loaders,
                    LoaderVersion = resolved.LoaderVersion
                };

                graph[dep.ProjectId] = depNode;

                // Queue for further resolution
                queue.Enqueue(new ResolutionContext
                {
                    Version = resolved,
                    Depth = ctx.Depth + 1,
                    RequiredBy = ctx.Version.ProjectId,
                    Kind = dep.Kind
                });

                visited.Add(dep.ProjectId);
            }
        }

        // Check for version conflicts (same mod required with different constraints)
        foreach (var (modId, requirements) in versionRequirements)
        {
            var distinctRanges = requirements
                .Where(r => !string.IsNullOrWhiteSpace(r.VersionRange))
                .Select(r => r.VersionRange!)
                .Distinct()
                .ToList();

            if (distinctRanges.Count > 1)
            {
                diagnostics.Add(new DependencyDiagnostic
                {
                    Severity = DependencyDiagnosticSeverity.Error,
                    Message = $"Conflito de versões para {modId.ExternalId}: {string.Join(" vs ", distinctRanges)}",
                    Subject = version.Name,
                    Remedy = "Ajuste as dependências dos modpacks para usar versões compatíveis.",
                    ProjectId = modId
                });
            }
        }

        // Build final graph
        var nodes = graph.Values.Select(n => new ResolvedDependency
        {
            ProjectId = n.ProjectId,
            VersionId = n.VersionId,
            VersionName = n.VersionName,
            FileId = n.Files?.Count > 0 ? n.Files[0].Path : null,
            FileName = n.Files?.Count > 0 ? Path.GetFileName(n.Files[0].Path) : null,
            DownloadUrl = n.Files?.Count > 0 ? n.Files[0].DownloadUrl : null,
            Hashes = n.Files?.Count > 0 ? n.Files[0].Hashes : [],
            Size = n.Files?.Sum(static f => f.Size) ?? 0,
            IsOptional = false,
            Source = n.Source
        }).ToList();

        var edges = new List<(ModpackId From, ModpackId To)>();
        foreach (var (modId, node) in graph)
        {
            if (node.Dependencies != null)
            {
                foreach (var dep in node.Dependencies)
                {
                    edges.Add((modId, dep.ProjectId));
                }
            }
        }

        var result = new DependencyResolutionResult
        {
            Success = !diagnostics.Any(d => d.Severity == DependencyDiagnosticSeverity.Error),
            Graph = new DependencyGraph
            {
                Nodes = nodes,
                Edges = edges
            },
            Diagnostics = diagnostics,
            Unresolved = [.. diagnostics.Where(d => d.Severity == DependencyDiagnosticSeverity.Error)
                .Select(d => d.ProjectId)
                .Where(p => p.HasValue)
                .Select(p => p.GetValueOrDefault())
                .Where(p => !graph.ContainsKey(p))
                .Cast<ModpackId>()
                .ToArray()]
        };

        return result;
    }

    private async Task<ModpackVersion?> ResolveDependencyAsync(
        ModpackDependency dep,
        ResolutionContext ctx,
        CancellationToken cancellationToken)
    {
        var providers = _registry.GetEnabled();

        // Find a provider that has this project
        foreach (var provider in providers)
        {
            if (!provider.Capabilities.HasFlag(ProviderCapabilities.Versions))
                continue;

            try
            {
                var versions = await provider.GetVersionsAsync(dep.ProjectId.ExternalId, cancellationToken);
                if (versions.Count == 0) continue;

                // Filter by version range if specified
                var candidates = versions.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(dep.VersionRange))
                {
                    candidates = candidates.Where(v => VersionSatisfiesRange(v.ExternalVersionId, dep.VersionRange));
                }

                // Filter by Minecraft version
                if (dep.MinecraftVersions.Count > 0)
                {
                    candidates = candidates.Where(v =>
                        v.MinecraftVersions.Any(mv => dep.MinecraftVersions.Contains(mv)));
                }

                // Filter by loader
                if (dep.Loaders.Count > 0)
                {
                    candidates = candidates.Where(v =>
                        v.Loaders.Any(l => dep.Loaders.Contains(l)));
                }

                // Select the best version (highest that satisfies constraints)
                var best = candidates
                    .OrderByDescending(v => v.ExternalVersionId, Comparer<string>.Create(VersionComparer.Compare))
                    .FirstOrDefault();

                if (best != null)
                    return best;
            }
            catch
            {
                // Provider unavailable or error - try next
                continue;
            }
        }

        return null;
    }

    private static bool VersionSatisfiesRange(string version, string range)
    {
        // Simple range parsing: ">=1.0.0", "<=2.0.0", "1.0.0 - 2.0.0", "~1.0.0", "^1.0.0"
        // For simplicity, we handle basic cases
        if (range.StartsWith(">=", StringComparison.Ordinal))
        {
            return VersionComparer.SatisfiesMin(version, range[2..].Trim());
        }
        if (range.StartsWith("<=", StringComparison.Ordinal))
        {
            return VersionComparer.SatisfiesMax(version, range[2..].Trim());
        }
        if (range.StartsWith('>'))
        {
            return VersionComparer.Compare(version, range[1..].Trim()) > 0;
        }
        if (range.StartsWith('<'))
        {
            return VersionComparer.Compare(version, range[1..].Trim()) < 0;
        }
        if (range.Contains(" - "))
        {
            var parts = range.Split(" - ", StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                return VersionComparer.InRange(version, parts[0].Trim(), parts[1].Trim());
            }
        }
// Tilde (~) = allow patch updates: ~1.2.3 = >=1.2.3 <1.3.0 (exclusive upper)
        if (range.StartsWith('~'))
        {
            var baseVersion = range[1..].Trim();
            var parts = baseVersion.Split('.');
            if (parts.Length >= 2)
            {
                var min = baseVersion;
                var max = $"{parts[0]}.{int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) + 1}.0";
                return VersionComparer.SatisfiesMin(version, min) && VersionComparer.Compare(version, max) < 0;
            }
        }
// Caret (^) = allow minor updates: ^1.2.3 = >=1.2.3 <2.0.0 (exclusive upper)
        if (range.StartsWith('^'))
        {
            var baseVersion = range[1..].Trim();
            var parts = baseVersion.Split('.');
            if (parts.Length >= 1)
            {
                var min = baseVersion;
                var max = $"{int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) + 1}.0.0";
                return VersionComparer.SatisfiesMin(version, min) && VersionComparer.Compare(version, max) < 0;
            }
        }
        // Exact match
        return string.Equals(version, range, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMinecraftCompatible(ModpackVersion resolved, ModpackDependency dep, ResolutionContext ctx)
    {
        var requiredVersions = dep.MinecraftVersions.Count > 0 ? dep.MinecraftVersions : ctx.Version.MinecraftVersions;
        if (requiredVersions.Count == 0) return true;

        return resolved.MinecraftVersions.Any(mv => requiredVersions.Contains(mv));
    }

    private static bool IsLoaderCompatible(ModpackVersion resolved, ModpackDependency dep, ResolutionContext ctx)
    {
        var requiredLoaders = dep.Loaders.Count > 0 ? dep.Loaders : ctx.Version.Loaders;
        if (requiredLoaders.Count == 0) return true;

        return resolved.Loaders.Any(l => requiredLoaders.Contains(l));
    }

    // Internal classes
    private sealed class ResolvedNode
    {
        public required ModpackId ProjectId { get; init; }
        public required string VersionId { get; init; }
        public required string VersionName { get; init; }
        public required IReadOnlyList<ModpackFile> Files { get; init; }
        public required IReadOnlyList<ModpackDependency> Dependencies { get; init; }
        public required IReadOnlyList<string> MinecraftVersions { get; init; }
        public required IReadOnlyList<ModpackLoader> Loaders { get; init; }
        public string? LoaderVersion { get; init; }
        public ModpackSource Source { get; init; }
    }

    private sealed class ResolutionContext
    {
        public required ModpackVersion Version { get; init; }
        public required int Depth { get; init; }
        public required ModpackId? RequiredBy { get; init; }
        public required DependencyKind Kind { get; init; }
    }

    private sealed class VersionRequirement
    {
        public string? VersionRange { get; init; }
        public required ModpackId RequiredBy { get; init; }
        public required DependencyKind Kind { get; init; }
        public required IReadOnlyList<string> MinecraftVersions { get; init; }
        public required IReadOnlyList<ModpackLoader> Loaders { get; init; }
    }
}