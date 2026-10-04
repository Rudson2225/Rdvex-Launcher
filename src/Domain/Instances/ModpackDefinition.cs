namespace RedeNerd.Domain.Instances;

/// <summary>
/// Definition of a modpack to be installed. Used by the modpack installation
/// flow (FASE 8). This is the input to <c>ModpackInstaller</c>.
/// </summary>
/// <remarks>
/// This type is prepared for the future modpack installation feature. It is
/// not yet consumed by any installer — the infrastructure for downloading
/// loaders and resolving dependencies does not exist yet.
/// </remarks>
public sealed record ModpackDefinition
{
    /// <summary>Minecraft version (e.g., "1.20.1").</summary>
    public required string MinecraftVersion { get; init; }

    /// <summary>Mod loader (vanilla, forge, fabric, neoforge).</summary>
    public required string Loader { get; init; } = "vanilla";

    /// <summary>Loader version (e.g., "47.2.0" for Forge 1.20.1).</summary>
    public string? LoaderVersion { get; init; }

    /// <summary>Mods to install.</summary>
    public IReadOnlyList<ModInfo> Mods { get; init; } = [];

    /// <summary>Config files to install (path → content).</summary>
    public IReadOnlyDictionary<string, string> Configs { get; init; } =
        new Dictionary<string, string>();

    /// <summary>Resource packs to install.</summary>
    public IReadOnlyList<string> ResourcePacks { get; init; } = [];

    /// <summary>Shader packs to install.</summary>
    public IReadOnlyList<string> ShaderPacks { get; init; } = [];

    /// <summary>Overrides to extract into the instance (e.g., from a CurseForge zip).</summary>
    public IReadOnlyList<string> Overrides { get; init; } = [];

    /// <summary>Display name for the modpack.</summary>
    public string? Name { get; init; }

    /// <summary>Author of the modpack.</summary>
    public string? Author { get; init; }

    /// <summary>Description of the modpack.</summary>
    public string? Description { get; init; }

    /// <summary>Validate the definition. Throws <see cref="ArgumentException"/> for invalid values.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(MinecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(Loader);

        if (LoaderVersion is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(LoaderVersion);
        }
    }
}
