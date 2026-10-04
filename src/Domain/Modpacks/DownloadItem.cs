namespace RedeNerd.Domain.Modpacks;

public enum DownloadPriority
{
    /// <summary>Speculative work; abandoned without complaint if the user does something else.</summary>
    Background = 0,

    /// <summary>Keeping an installed instance up to date.</summary>
    Maintenance = 1,

    /// <summary>Fixing a verified break.</summary>
    Repair = 2,

    /// <summary>The user is watching a progress bar right now.</summary>
    Interactive = 3,
}

public enum FileVerificationPolicy
{
    /// <summary>Fail the item if the strongest available hash does not match.</summary>
    Enforce = 0,

    /// <summary>Record the mismatch and continue. Only for content with no hash at all.</summary>
    Warn = 1,

    /// <summary>Refuse to install; used for signed network content.</summary>
    EnforceSigned = 2,
}

/// <summary>One concrete transfer, fully resolved. The download engine takes no decisions.</summary>
public sealed record DownloadItem
{
    public required string Path { get; init; }

    public required string Url { get; init; }

    public IReadOnlyList<string> Mirrors { get; init; } = [];

    public long Size { get; init; }

    public IReadOnlyList<FileHash> Hashes { get; init; } = [];

    public bool IsArchive { get; init; }

    public DownloadPriority Priority { get; init; } = DownloadPriority.Interactive;

    public DownloadState State { get; init; } = DownloadState.Pending;

    public ModpackSource Source { get; init; } = ModpackSource.Unknown;

    public ModpackLicense? License { get; init; }

    public FileVerificationPolicy VerificationPolicy { get; init; } = FileVerificationPolicy.Enforce;

    /// <summary>Populated when the caller already holds the file; the engine skips the transfer.</summary>
    public string? LocalPath { get; init; }

    public FileHash? VerificationHash =>
        Hashes.FirstOrDefault(static h => h.IsAuthoritative)
        ?? Hashes.OrderByDescending(static h => h.Strength).FirstOrDefault();
}

public sealed record DownloadPlan
{
    public required ModpackId ProjectId { get; init; }

    public required string VersionId { get; init; }

    public string? VersionName { get; init; }

    public IReadOnlyList<DownloadItem> Items { get; init; } = [];

    public IReadOnlyList<DependencyDiagnostic> Diagnostics { get; init; } = [];

    public long TotalBytes => Items.Sum(static i => i.Size);

    public int TotalFiles => Items.Count;

    /// <summary>Items we can verify; the UI must not claim "verified" otherwise.</summary>
    public int VerifiableItems => Items.Count(static i => i.Hashes.Count > 0);

    public bool IsComplete => Items.Count > 0;

    public static DownloadPlan Empty(ModpackId projectId, string versionId) => new()
    {
        ProjectId = projectId,
        VersionId = versionId,
    };
}

public sealed record DownloadProgress
{
    public required string Path { get; init; }

    public long BytesReceived { get; init; }

    public long TotalBytes { get; init; }

    public DownloadState State { get; init; }

    public double BytesPerSecond { get; init; }

    public TimeSpan? EstimatedTimeRemaining { get; init; }

    public string? Error { get; init; }

    public double Fraction => TotalBytes <= 0 ? 0d : Math.Clamp((double)BytesReceived / TotalBytes, 0d, 1d);
}

public enum DownloadState
{
    Pending = 0,
    Queued = 1,
    Running = 2,
    Paused = 3,
    Verifying = 4,
    Completed = 5,
    Failed = 6,
    Cancelled = 7,
    Skipped = 8,
}

/// <summary>Aggregate progress across a whole plan, which is what the player actually sees.</summary>
public sealed record DownloadPlanProgress
{
    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public long BytesCompleted { get; init; }

    public long BytesTotal { get; init; }

    public double BytesPerSecond { get; init; }

    public TimeSpan? EstimatedTimeRemaining { get; init; }

    public DownloadState State { get; init; } = DownloadState.Pending;

    public double Fraction => BytesTotal <= 0 ? 0d : Math.Clamp((double)BytesCompleted / BytesTotal, 0d, 1d);

    public double FileFraction => FilesTotal <= 0 ? 0d : (double)FilesCompleted / FilesTotal;
}
