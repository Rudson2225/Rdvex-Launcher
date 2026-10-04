namespace RedeNerd.Domain.Modpacks;

public enum DependencyKind
{
    Required = 0,
    Optional = 1,
    Embedded = 2,
    Incompatible = 3,
    Tool = 4,
}

/// <summary>
/// An edge in the dependency graph.
///
/// The graph is asymmetric on purpose: "mod X needs Fabric API >= 0.100" is a
/// statement about X, and inverting it during resolution is how solvers end up
/// with contradictory requirements instead of a clear error.
/// </summary>
public sealed record ModpackDependency
{
    public required ModpackId ProjectId { get; init; }

    public required DependencyKind Kind { get; init; }

    public string? VersionRange { get; init; }

    public string? VersionFileId { get; init; }

    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    public IReadOnlyList<ModpackLoader> Loaders { get; init; } = [];

    public string? DisplayName { get; init; }

    /// <summary>Set when this edge is an incompatibility rather than a requirement.</summary>
    public string? IncompatibilityReason { get; init; }

    public static ModpackDependency Required(
        ModpackId projectId,
        string? versionRange = null,
        IReadOnlyList<string>? minecraftVersions = null,
        IReadOnlyList<ModpackLoader>? loaders = null) => new()
        {
            ProjectId = projectId,
            Kind = DependencyKind.Required,
            VersionRange = versionRange,
            MinecraftVersions = minecraftVersions ?? [],
            Loaders = loaders ?? [],
        };

    public static ModpackDependency Optional(ModpackId projectId, string? versionRange = null) => new()
    {
        ProjectId = projectId,
        Kind = DependencyKind.Optional,
        VersionRange = versionRange,
    };

    public static ModpackDependency Incompatible(ModpackId projectId, string? reason = null) => new()
    {
        ProjectId = projectId,
        Kind = DependencyKind.Incompatible,
        IncompatibilityReason = reason,
    };
}
