namespace RedeNerd.Domain.Instances;

/// <summary>
/// Representa uma instância instalada localmente.
/// </summary>
public sealed record LauncherInstance
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string MinecraftVersion { get; init; }
    public required string ModLoader { get; init; }
    public string? LoaderVersion { get; init; }
    public int? JavaMajorVersion { get; init; }
    public required long SizeBytes { get; init; }
    public required string InstallPath { get; init; }
    public string? CatalogId { get; init; }
}