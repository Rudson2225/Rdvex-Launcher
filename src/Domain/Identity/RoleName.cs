namespace RedeNerd.Domain.Identity;

public enum RoleName
{
    SuperAdmin = 0,
    Admin = 1,
    Moderator = 2,
    Developer = 3,
    Support = 4,
    Viewer = 5,
}

public static class Permissions
{
    public const string ServersRead = "servers.read";
    public const string ServersWrite = "servers.write";
    public const string ModpacksRead = "modpacks.read";
    public const string ModpacksWrite = "modpacks.write";
    public const string ProvidersRead = "providers.read";
    public const string ProvidersWrite = "providers.write";
    public const string UsersRead = "users.read";
    public const string UsersWrite = "users.write";
    public const string NewsWrite = "news.write";
    public const string CommunityLinksRead = "community.links.read";
    public const string CommunityLinksWrite = "community.links.write";
    public const string AuditRead = "audit.read";
    public const string SettingsWrite = "settings.write";

    public static IReadOnlyList<string> All { get; } =
    [
        ServersRead, ServersWrite,
        ModpacksRead, ModpacksWrite,
        ProvidersRead, ProvidersWrite,
        UsersRead, UsersWrite,
        NewsWrite,
        CommunityLinksRead, CommunityLinksWrite,
        AuditRead,
        SettingsWrite,
    ];

    /// <summary>
    /// Default grant per role. Least privilege: a role only ever holds the
    /// permissions its job description requires, and SettingsWrite stays exclusive
    /// to SuperAdmin so a compromised Admin cannot rewrite the brand or the
    /// provider configuration.
    /// </summary>
    public static IReadOnlyList<string> ForRole(RoleName role) => role switch
    {
        RoleName.SuperAdmin => All,

        RoleName.Admin =>
        [
            ServersRead, ServersWrite,
            ModpacksRead, ModpacksWrite,
            ProvidersRead,
            UsersRead,
            NewsWrite,
            CommunityLinksRead, CommunityLinksWrite,
            AuditRead,
        ],

        RoleName.Moderator =>
        [
            ServersRead, ServersWrite,
            NewsWrite,
            CommunityLinksRead,
            UsersRead,
        ],

        RoleName.Developer =>
        [
            ModpacksRead, ModpacksWrite,
            ProvidersRead, ProvidersWrite,
            ServersRead,
            AuditRead,
        ],

        RoleName.Support =>
        [
            ServersRead,
            UsersRead,
            CommunityLinksRead,
        ],

        RoleName.Viewer =>
        [
            ServersRead,
            ModpacksRead,
            CommunityLinksRead,
        ],

        _ => [],
    };
}
