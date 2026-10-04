namespace RedeNerd.Domain.Modpacks;

/// <summary>
/// The mod loader that runs a modpack. Unknown loaders must not be fatal: a
/// provider may add one this build has never heard of, and the correct behaviour
/// is to show it and let the user decide, not to crash or lie.
/// </summary>
public enum ModpackLoader
{
    Unknown = 0,
    Vanilla = 1,
    Fabric = 2,
    Forge = 3,
    NeoForge = 4,
    Quilt = 5,
    Rift = 6,
    Bukkit = 7,
    Paper = 8,
    Purpur = 9,
    Velocity = 10,
    Liteloader = 11,
    ModLoader = 12,
    Other = 255,
}

public static class ModpackLoaders
{
    /// <summary>
    /// Loaders that run a normal client on a normal JVM. Server-side-only loaders
    /// are excluded because the launcher launches a client, never a server.
    /// </summary>
    public static IReadOnlyList<ModpackLoader> ClientLoaders { get; } =
    [
        ModpackLoader.Fabric,
        ModpackLoader.Forge,
        ModpackLoader.NeoForge,
        ModpackLoader.Quilt,
        ModpackLoader.Liteloader,
        ModpackLoader.ModLoader,
    ];

    public static ModpackLoader Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ModpackLoader.Unknown;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "minecraft" or "vanilla" => ModpackLoader.Vanilla,
            "fabric" => ModpackLoader.Fabric,
            "forge" => ModpackLoader.Forge,
            "neoforge" => ModpackLoader.NeoForge,
            "quilt" => ModpackLoader.Quilt,
            "rift" => ModpackLoader.Rift,
            "bukkit" => ModpackLoader.Bukkit,
            "paper" => ModpackLoader.Paper,
            "purpur" => ModpackLoader.Purpur,
            "velocity" => ModpackLoader.Velocity,
            "liteloader" => ModpackLoader.Liteloader,
            "modloader" => ModpackLoader.ModLoader,
            _ => ModpackLoader.Other,
        };
    }

    public static string ToApiString(this ModpackLoader loader) => loader switch
    {
        ModpackLoader.Vanilla => "vanilla",
        ModpackLoader.Fabric => "fabric",
        ModpackLoader.Forge => "forge",
        ModpackLoader.NeoForge => "neoforge",
        ModpackLoader.Quilt => "quilt",
        ModpackLoader.Rift => "rift",
        ModpackLoader.Bukkit => "bukkit",
        ModpackLoader.Paper => "paper",
        ModpackLoader.Purpur => "purpur",
        ModpackLoader.Velocity => "velocity",
        ModpackLoader.Liteloader => "liteloader",
        ModpackLoader.ModLoader => "modloader",
        ModpackLoader.Other => "other",
        _ => "unknown",
    };

    public static string ToDisplayName(this ModpackLoader loader) => loader switch
    {
        ModpackLoader.Vanilla => "Minecraft",
        ModpackLoader.Fabric => "Fabric",
        ModpackLoader.Forge => "Forge",
        ModpackLoader.NeoForge => "NeoForge",
        ModpackLoader.Quilt => "Quilt",
        ModpackLoader.Rift => "Rift",
        ModpackLoader.Bukkit => "Bukkit",
        ModpackLoader.Paper => "Paper",
        ModpackLoader.Purpur => "Purpur",
        ModpackLoader.Velocity => "Velocity",
        ModpackLoader.Liteloader => "LiteLoader",
        ModpackLoader.ModLoader => "ModLoader",
        ModpackLoader.Other => "Outro",
        _ => "Desconhecido",
    };

    /// <summary>True when the loader installs mods as plain jars under <c>mods/</c>.</summary>
    public static bool UsesModsFolder(this ModpackLoader loader) => loader is
        ModpackLoader.Fabric or ModpackLoader.Forge or ModpackLoader.NeoForge or
        ModpackLoader.Quilt or ModpackLoader.Rift or ModpackLoader.Liteloader or
        ModpackLoader.ModLoader;
}
