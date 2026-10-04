namespace RedeNerd.Domain.Servers;

public enum ServerStatus
{
    Unknown = 0,
    Online = 1,
    Offline = 2,
    Maintenance = 3,
    Starting = 4,
}

public sealed record ServerPlayer
{
    public required string Name { get; init; }

    public string? Id { get; init; }

    public string? AvatarUrl { get; init; }
}

/// <summary>A server run by the network. Published from the admin panel.</summary>
public sealed record NetworkServer
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required string Address { get; init; }

    public int Port { get; init; } = 25565;

    public string? Description { get; init; }

    public string? BannerUrl { get; init; }

    public string? IconUrl { get; init; }

    public ServerStatus Status { get; init; } = ServerStatus.Unknown;

    public string? MinecraftVersion { get; init; }

    public int PlayerCount { get; init; }

    public int MaxPlayers { get; init; }

    /// <summary>
    /// Set when joining requires a modpack. Null means plain vanilla — the launcher
    /// must offer "Jogar" directly and must not start an install the player did not ask for.
    /// </summary>
    public Guid? RequiredModpackProjectId { get; init; }

    public string? RequiredModpackName { get; init; }

    public string? RequiredModpackVersionId { get; init; }

    public string? ModpackLoaderName { get; init; }

    public bool RequiresModpack => RequiredModpackProjectId is not null;

    public string? Motd { get; init; }

    public IReadOnlyList<string> Mods { get; init; } = [];

    public int SortOrder { get; init; }

    public bool IsVisible { get; init; } = true;

    public DateTimeOffset? LastCheckedAt { get; init; }

    public string DisplayAddress => Port == 25565 ? Address : $"{Address}:{Port}";
}
