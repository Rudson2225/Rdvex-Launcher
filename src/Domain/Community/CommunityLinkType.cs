namespace RedeNerd.Domain.Community;

public enum CommunityLinkType
{
    Instagram = 0,
    TikTok = 1,
    YouTube = 2,
    Discord = 3,
    Website = 4,
    Other = 255,
}

/// <summary>
/// A link to one of the network's channels.
///
/// The URL is data owned by the admin panel, never hardcoded in a view. Nothing
/// here trusts the stored value: the same validation that guards writes also runs
/// on read, so a row that somehow bypassed the policy (a direct DB edit, a bad
/// migration) still cannot put a <c>javascript:</c> URL in front of a player.
/// </summary>
public sealed record CommunityLink
{
    public required CommunityLinkType Type { get; init; }

    public required string Name { get; init; }

    public required Uri Url { get; init; }

    public bool Enabled { get; init; } = true;

    public string? Description { get; init; }

    public int SortOrder { get; init; }

    /// <summary>
    /// Discord is the network's primary community channel and gets visual priority
    /// on the launcher home. This is presentation intent expressed in data, not a
    /// hardcoded special case in a view.
    /// </summary>
    public bool IsFeatured => Type == CommunityLinkType.Discord;

}

public static class CommunityLinkTypes
{
    public static string ToApiString(this CommunityLinkType type) => type switch
    {
        CommunityLinkType.Instagram => "instagram",
        CommunityLinkType.TikTok => "tiktok",
        CommunityLinkType.YouTube => "youtube",
        CommunityLinkType.Discord => "discord",
        CommunityLinkType.Website => "website",
        _ => "other",
    };

    public static CommunityLinkType ParseApiString(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "instagram" => CommunityLinkType.Instagram,
        "tiktok" => CommunityLinkType.TikTok,
        "youtube" => CommunityLinkType.YouTube,
        "discord" => CommunityLinkType.Discord,
        "website" => CommunityLinkType.Website,
        _ => CommunityLinkType.Other,
    };
}
