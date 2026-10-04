namespace RedeNerd.Infrastructure.Providers;

/// <summary>
/// The providers this installation has, keyed by configuration id.
///
/// Both halves of "is this provider on" have to agree before it is used: the
/// configuration list says whether the deployment wires it up at all, and the state
/// store says whether an administrator has since switched it off.
/// </summary>
public sealed class ProviderOptions
{
    public const string SectionName = "Providers";

    /// <summary>
    /// Provider ids to wire up. Ids are matched case-insensitively, because the same
    /// id is written by hand in configuration and by providers at registration.
    /// </summary>
    public List<string> Enabled { get; set; } = ["network", "curseforge"];

    /// <summary>
    /// Per-provider settings, keyed by id. The comparer is case-insensitive so an entry
    /// spelled <c>CurseForge</c> still matches the provider that registered as
    /// <c>curseforge</c>.
    /// </summary>
    public Dictionary<string, ProviderEntryOptions> Entries { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}