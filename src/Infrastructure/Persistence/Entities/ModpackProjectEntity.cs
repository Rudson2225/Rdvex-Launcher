using RedeNerd.Domain.Community;
using RedeNerd.Domain.Identity;
using RedeNerd.Domain.News;
using RedeNerd.Domain.Servers;

namespace RedeNerd.Infrastructure.Persistence.Entities;

/// <summary>
/// Persistence shape of a modpack project.
///
/// Identity is <c>(source, external_id)</c>, never the external id alone: two
/// providers can hand out the same numeric id for two different packs, so
/// <c>ProviderId</c> is stored separately and
/// is part of the uniqueness rule — without it two third-party providers would
/// overwrite each other.
/// </summary>
public sealed class ModpackProjectEntity
{
    public Guid Id { get; set; }

    /// <summary>Provider configuration id: "network", "curseforge", "ftb", ...</summary>
    public required string ProviderId { get; set; }

    /// <summary>Coarse origin, for the "Nossa Rede / CurseForge" grouping.</summary>
    public required string Source { get; set; }

    public required string ExternalId { get; set; }

    public string? Slug { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public string? IconUrl { get; set; }

    public string? LicenseId { get; set; }

    public string? LicenseName { get; set; }

    public string? LicenseUrl { get; set; }

    public string[] MinecraftVersions { get; set; } = [];

    public string[] Loaders { get; set; } = [];

    public string? WebsiteUrl { get; set; }

    public string? SourceUrl { get; set; }

    public long DownloadCount { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// The provider's raw response, verbatim, as jsonb. Written for debugging and
    /// re-normalisation; never read by business logic, which always goes through
    /// the canonical columns. This is the boundary that stops a provider's shape
    /// leaking into the domain (ARCHITECTURE.md §3.2).
    /// </summary>
    public string? RawPayload { get; set; }

    /// <summary>When the row was last reconciled against the provider.</summary>
    public DateTimeOffset? SyncedAt { get; set; }

    public List<ModpackVersionEntity> Versions { get; set; } = [];
}

/// <summary>An immutable installable snapshot. Never mutated: an update is a new row.</summary>
public sealed class ModpackVersionEntity
{
    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public ModpackProjectEntity Project { get; set; } = null!;

    public required string ExternalVersionId { get; set; }

    public required string Name { get; set; }

    public string[] MinecraftVersions { get; set; } = [];

    public string[] Loaders { get; set; } = [];

    public string ReleaseType { get; set; } = "Unknown";

    public DateTimeOffset? PublishedAt { get; set; }

    public string? Changelog { get; set; }

    public string? LoaderVersion { get; set; }

    public long TotalSize { get; set; }

    public string? RawPayload { get; set; }

    public List<ModpackFileEntity> Files { get; set; } = [];
}

/// <summary>One artefact the instance needs, with the digests it must satisfy.</summary>
public sealed class ModpackFileEntity
{
    public Guid Id { get; set; }

    public Guid VersionId { get; set; }

    public ModpackVersionEntity Version { get; set; } = null!;

    public required string Path { get; set; }

    public string? DownloadUrl { get; set; }

    public string[] Mirrors { get; set; } = [];

    public long Size { get; set; }

    /// <summary>
    /// Digests as jsonb, each carrying algorithm, value and provenance. A list,
    /// not columns: providers publish different algorithms, and the verification
    /// policy picks the strongest one present rather than assuming SHA-256.
    /// </summary>
    public required string Hashes { get; set; }

    public bool IsArchive { get; set; }

    public string? Source { get; set; }

    public string? LicenseId { get; set; }

    public bool IsRequired { get; set; } = true;
}

/// <summary>A server run by the network, published from the admin panel.</summary>
public sealed class NetworkServerEntity
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public required string Address { get; set; }

    public int Port { get; set; } = 25565;

    public string? Description { get; set; }

    public string? BannerUrl { get; set; }

    public string? IconUrl { get; set; }

    public ServerStatus Status { get; set; } = ServerStatus.Unknown;

    public string? MinecraftVersion { get; set; }

    public int PlayerCount { get; set; }

    public int MaxPlayers { get; set; }

    public Guid? RequiredModpackProjectId { get; set; }

    public string? RequiredModpackName { get; set; }

    public string? RequiredModpackVersionId { get; set; }

    public string? ModpackLoaderName { get; set; }

    public string? Motd { get; set; }

    public string[] Mods { get; set; } = [];

    public int SortOrder { get; set; }

    public bool IsVisible { get; set; } = true;

    public DateTimeOffset? LastCheckedAt { get; set; }
}

/// <summary>A news post on the launcher home. Managed entirely from the admin panel.</summary>
public sealed class NewsPostEntity
{
    public Guid Id { get; set; }

    public required string Title { get; set; }

    public string? Summary { get; set; }

    public string? Body { get; set; }

    public string? ImageUrl { get; set; }

    public NewsStatus Status { get; set; } = NewsStatus.Draft;

    public DateTimeOffset? PublishedAt { get; set; }

    public DateTimeOffset? ScheduledFor { get; set; }

    public bool IsPinned { get; set; }

    public string? AuthorName { get; set; }

    public string? ExternalUrl { get; set; }

    public int SortOrder { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedByUserId { get; set; }

    public UserEntity? UpdatedByUser { get; set; }
}

/// <summary>A link to one of the network's channels. Data, never hardcoded in a view.</summary>
public sealed class CommunityLinkEntity
{
    public Guid Id { get; set; }

    public CommunityLinkType Type { get; set; }

    public required string Name { get; set; }

    /// <summary>Stored as text and re-validated on read; a bad row still cannot reach a player.</summary>
    public required string Url { get; set; }

    public bool Enabled { get; set; } = true;

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Enable/disable state of a provider, toggled from the admin panel.</summary>
public sealed class ProviderStateEntity
{
    public required string ProviderId { get; set; }

    public bool IsEnabled { get; set; } = true;

    public string? DisplayName { get; set; }

    public int SortOrder { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedByUserId { get; set; }

    public UserEntity? UpdatedByUser { get; set; }
}

/// <summary>API key of a provider, encrypted at rest and write-only over the API.</summary>
public sealed class ProviderCredentialEntity
{
    public Guid Id { get; set; }

    public required string ProviderId { get; set; }

    public required string Label { get; set; }

    /// <summary>AES-GCM ciphertext from the secret store. The plaintext never touches the database.</summary>
    public required string ProtectedValue { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public Guid? CreatedByUserId { get; set; }

    public UserEntity? CreatedByUser { get; set; }
}

/// <summary>
/// An append-only record of a privileged action. Never updated, never deleted:
/// the value of an audit log is that it cannot be edited by the same person whose
/// actions it records.
/// </summary>
public sealed class AuditLogEntity
{
    public long Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? UserId { get; set; }

    public string? UserName { get; set; }

    public required string Action { get; set; }

    public string? EntityType { get; set; }

    public string? EntityId { get; set; }

    public string? Detail { get; set; }

    public bool Success { get; set; } = true;

    public string? FailureReason { get; set; }

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    public string? CorrelationId { get; set; }
}
