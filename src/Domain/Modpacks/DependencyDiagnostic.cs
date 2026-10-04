namespace RedeNerd.Domain.Modpacks;

public enum DependencyDiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// A single human-readable finding about the dependency graph.
///
/// Every diagnostic carries enough context to be acted on without opening a log:
/// which mod, what it wanted, what was found, and what would fix it. The UI is
/// expected to render <see cref="Message"/> verbatim — the user is not a graph
/// theorist and never needs to be (§63).
/// </summary>
public sealed record DependencyDiagnostic
{
    public required DependencyDiagnosticSeverity Severity { get; init; }

    /// <summary>Plain-language message, safe to show to a player. Portuguese.</summary>
    public required string Message { get; init; }

    public string? Subject { get; init; }

    public string? Required { get; init; }

    public string? Found { get; init; }

    public string? Remedy { get; init; }

    public ModpackId? ProjectId { get; init; }
}

/// <summary>A node in the resolved graph: a mod and the version that was chosen for it.</summary>
public sealed record ResolvedDependency
{
    public required ModpackId ProjectId { get; init; }

    public required string VersionId { get; init; }

    public string? VersionName { get; init; }

    public string? FileId { get; init; }

    public string? FileName { get; init; }

    public string? DownloadUrl { get; init; }

    public IReadOnlyList<FileHash> Hashes { get; init; } = [];

    public long Size { get; init; }

    public bool IsOptional { get; init; }

    public ModpackSource Source { get; init; } = ModpackSource.Unknown;
}

public sealed record DependencyGraph
{
    public IReadOnlyList<ResolvedDependency> Nodes { get; init; } = [];

    public IReadOnlyList<(ModpackId From, ModpackId To)> Edges { get; init; } = [];

    public long TotalSize => Nodes.Sum(static n => n.Size);
}

public sealed record DependencyResolutionResult
{
    public bool Success { get; init; }

    public DependencyGraph Graph { get; init; } = new();

    public IReadOnlyList<DependencyDiagnostic> Diagnostics { get; init; } = [];

    public IReadOnlyList<ModpackId> Unresolved { get; init; } = [];

    public bool HasErrors => Diagnostics.Any(static d => d.Severity == DependencyDiagnosticSeverity.Error);

    public static DependencyResolutionResult Failed(IReadOnlyList<DependencyDiagnostic> diagnostics) => new()
    {
        Success = false,
        Diagnostics = diagnostics,
    };
}
