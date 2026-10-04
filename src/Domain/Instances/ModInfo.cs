namespace RedeNerd.Domain.Instances;

/// <summary>
/// Information about a single mod installed in an instance.
/// </summary>
public sealed record ModInfo
{
    /// <summary>Unique identifier for the mod (mod ID from mods.toml or fabric.mod.json).</summary>
    public required string Id { get; init; }

    /// <summary>Display name of the mod.</summary>
    public required string Name { get; init; }

    /// <summary>Version of the mod.</summary>
    public string? Version { get; init; }

    /// <summary>Relative path to the mod file (e.g., "mods/examplemod-1.0.jar").</summary>
    public required string FilePath { get; init; }

    /// <summary>Whether the mod is enabled. Disabled mods have a .disabled extension.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>Size of the mod file in bytes.</summary>
    public long FileSize { get; init; }

    /// <summary>SHA-512 hash of the mod file, if known.</summary>
    public string? Sha512 { get; init; }

    /// <summary>Loader this mod is for (Forge, Fabric, etc.).</summary>
    public string? Loader { get; init; }

    /// <summary>Minecraft versions this mod supports.</summary>
    public IReadOnlyList<string> MinecraftVersions { get; init; } = [];

    /// <summary>Mod authors.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>Short description of the mod.</summary>
    public string? Description { get; init; }
}
