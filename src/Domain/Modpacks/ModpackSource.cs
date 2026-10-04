namespace RedeNerd.Domain.Modpacks;

/// <summary>
/// Identifies where a modpack or file originated. Modelled as a closed set with an
/// escape hatch rather than a plain string so that adding a provider can never
/// break an older launcher, while the common cases stay exhaustively checkable.
/// </summary>
public enum ModpackSource
{
    Unknown = 0,
    Network = 1,
    CurseForge = 2,

    /// <summary>
    /// A provider this build does not know about (FTB, ATLauncher, or anything
    /// added after this client shipped). Carries the raw id so the UI can still
    /// display the source honestly instead of claiming it is "unknown".
    /// </summary>
    Other = 255,
}

public static class ModpackSources
{
    public const string NetworkId = "network";
    public const string CurseForgeId = "curseforge";

    /// <summary>Providers that are known to this build, in display order.</summary>
    public static IReadOnlyList<ModpackSource> All { get; } =
    [
        ModpackSource.Network,
        ModpackSource.CurseForge,
    ];

    public static ModpackSource Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => ModpackSource.Unknown,
        NetworkId or "nossa-rede" or "nossa_rede" => ModpackSource.Network,
        CurseForgeId or "curseforge" => ModpackSource.CurseForge,
        _ => ModpackSource.Other,
    };

    public static string ToApiString(this ModpackSource source) => source switch
    {
        ModpackSource.Network => NetworkId,
        ModpackSource.CurseForge => CurseForgeId,
        ModpackSource.Other => "other",
        _ => "unknown",
    };

    public static string ToDisplayName(this ModpackSource source) => source switch
    {
        ModpackSource.Network => "Nossa Rede",
        ModpackSource.CurseForge => "CurseForge",
        ModpackSource.Other => "Outra fonte",
        _ => "Desconhecida",
    };
}
