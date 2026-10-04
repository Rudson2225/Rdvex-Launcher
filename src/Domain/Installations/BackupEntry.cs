using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Domain.Installations;

public enum InstanceState
{
    /// <summary>Folder exists but the manifest is missing or unreadable.</summary>
    Incomplete = 0,

    Installing = 1,
    Ready = 2,
    NeedsRepair = 3,
    Updating = 4,
    Failed = 5,
    Pinned = 6,
}

/// <summary>
/// One entry in <c>instance.json</c> — the expected state of a single file inside
/// an installed modpack. This is what verification compares against reality and
/// what repair uses to decide the minimum set of files to re-fetch.
/// </summary>
public sealed record ManifestFileEntry
{
    public required string Path { get; init; }

    public long Size { get; init; }

    /// <summary>Lower-case hex SHA-512. Always present, even when the provider only gave us SHA-1.</summary>
    public required string Sha512 { get; init; }

    public string? Sha1 { get; init; }

    /// <summary>True when the digest above came from the provider rather than from us.</summary>
    public bool IsProviderAuthoritative { get; init; }

    public ModpackSource Source { get; init; } = ModpackSource.Unknown;

    public string? License { get; init; }

    public string? DownloadUrl { get; init; }

    public bool IsRequired { get; init; } = true;
}

public sealed record ManifestProvenance
{
    public required ModpackSource Source { get; init; }

    public required string ProjectId { get; init; }

    public required string VersionId { get; init; }

    public string? ProviderName { get; init; }

    public DateTimeOffset InstalledAt { get; init; }

    /// <summary>True when the manifest carried a valid release signature.</summary>
    public bool IsSigned { get; init; }

    public string? Signature { get; init; }

    public string? KeyId { get; init; }
}

/// <summary>
/// The instance manifest (ARCHITECTURE.md §6). Written last, after a successful
/// commit, and treated as the only source of truth about what should be on disk.
///
/// <see cref="ManifestSha512"/> is a hash of the canonical body, which makes a
/// truncated or partially-written manifest detectable on its own — without a
/// database and without a second copy of the truth.
/// </summary>
public sealed record InstanceManifest
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string InstanceId { get; init; }

    public required string InstanceName { get; init; }

    public string MinecraftVersion { get; init; } = string.Empty;

    public string Loader { get; init; } = "vanilla";

    public string? LoaderVersion { get; init; }

    public string? JavaMajorVersion { get; init; }

    public IReadOnlyList<ManifestFileEntry> Files { get; init; } = [];

    public required ManifestProvenance Provenance { get; init; }

    /// <summary>Set when the user pinned this version; upgrades must then ask first.</summary>
    public bool IsPinned { get; init; }

    public DateTimeOffset? LastVerifiedAt { get; init; }

    /// <summary>Hex SHA-512 over the canonical serialisation of every other field.</summary>
    public string? ManifestSha512 { get; init; }

    public long TotalSize => Files.Sum(static f => f.Size);

    public string SourceName => Provenance.Source.ToDisplayName();
}

public enum VerificationVerdict
{
    Ok = 0,
    Missing = 1,
    Corrupt = 2,
    SizeMismatch = 3,
    Unreadable = 4,
}

/// <summary>Outcome of checking one expected file against the filesystem.</summary>
public sealed record FileVerificationResult
{
    public required string Path { get; init; }

    public required VerificationVerdict Verdict { get; init; }

    public long ActualSize { get; init; }

    public long ExpectedSize { get; init; }

    public string? Detail { get; init; }

    public bool NeedsRepair => Verdict != VerificationVerdict.Ok;
}

/// <summary>Everything verification learned about an instance, and nothing it decided yet.</summary>
public sealed record InstanceVerificationReport
{
    public required string InstanceId { get; init; }

    public IReadOnlyList<FileVerificationResult> Files { get; init; } = [];

    /// <summary>Files present on disk that the manifest does not expect.</summary>
    public IReadOnlyList<string> UnexpectedFiles { get; init; } = [];

    public IReadOnlyList<string> Problems { get; init; } = [];

    public bool IsManifestReadable { get; init; } = true;

    public int CheckedCount => Files.Count;

    public IReadOnlyList<FileVerificationResult> Missing => Files
        .Where(static f => f.Verdict == VerificationVerdict.Missing).ToList();

    public IReadOnlyList<FileVerificationResult> Corrupt => Files
        .Where(static f => f.Verdict is VerificationVerdict.Corrupt or VerificationVerdict.SizeMismatch).ToList();

    public bool IsHealthy => IsManifestReadable && Files.All(static f => !f.NeedsRepair);

    public int RepairableCount => Files.Count(static f => f.NeedsRepair);
}

public sealed record BackupEntry
{
    public required string Id { get; init; }

    public required string InstanceId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public string? Reason { get; init; }

    public long SizeBytes { get; init; }

    public int FileCount { get; init; }

    public bool IsValid { get; init; } = true;
}
