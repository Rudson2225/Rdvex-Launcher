namespace RedeNerd.Domain.Modpacks;

public enum ReleaseType
{
    Unknown = 0,
    Release = 1,
    Beta = 2,
    Alpha = 3,
}

public static class ReleaseTypes
{
    public static ReleaseType Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "release" => ReleaseType.Release,
        "beta" => ReleaseType.Beta,
        "alpha" => ReleaseType.Alpha,
        _ => ReleaseType.Unknown,
    };
}

public sealed record ModpackAuthor
{
    public required string Name { get; init; }

    public string? Url { get; init; }

    public string? AvatarUrl { get; init; }
}

public sealed record ModpackLicense
{
    public required string Id { get; init; }

    public string? Name { get; init; }

    public string? Url { get; init; }
}

public sealed record ModpackCategory
{
    public required string Id { get; init; }

    public required string Name { get; init; }
}

/// <summary>
/// One artefact that must exist inside the instance for the modpack to run.
///
/// A file knows where it came from and what it is supposed to hash to. It does not
/// know how it will be downloaded — that is the download engine's business — which
/// is what lets the same model describe a CurseForge CDN object and a file we
/// signed ourselves.
/// </summary>
public sealed record ModpackFile
{
    /// <summary>Path relative to the instance root, always with '/' separators.</summary>
    public required string Path { get; init; }

    /// <summary>Where the bytes come from. Null for files the user supplies manually.</summary>
    public string? DownloadUrl { get; init; }

    public IReadOnlyList<string> Mirrors { get; init; } = [];

    public long Size { get; init; }

    public IReadOnlyList<FileHash> Hashes { get; init; } = [];

    /// <summary>True when the payload is an archive that must be expanded, not copied.</summary>
    public bool IsArchive { get; init; }

    public ModpackSource Source { get; init; } = ModpackSource.Unknown;

    public ModpackLicense? License { get; init; }

    /// <summary>When false the file may be skipped without failing the install.</summary>
    public bool IsRequired { get; init; } = true;

    public FileHash? StrongestHash =>
        Hashes.Count == 0 ? null : Hashes.MaxBy(static h => h.Strength);

    /// <summary>
    /// The hash an installer is allowed to enforce. A weaker authoritative hash
    /// still beats a stronger computed one, because a provider assertion we can
    /// check against is worth more than our own observation of a bad download.
    /// </summary>
    public FileHash? VerificationHash =>
        Hashes.FirstOrDefault(static h => h.IsAuthoritative)
        ?? Hashes.OrderByDescending(static h => h.Strength).FirstOrDefault();

    public bool IsVerifiedAgainst(HashProvenance provenance) => provenance switch
    {
        HashProvenance.Provider => VerificationHash is { IsAuthoritative: true },
        HashProvenance.LocallyComputed => Hashes.Count > 0,
        HashProvenance.SignatureVerified => Hashes.Count > 0,
        _ => false,
    };

    public bool Matches(string relativePath) =>
        string.Equals(NormalizePath(relativePath), Path, StringComparison.Ordinal);

    public static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return path.Replace('\\', '/').TrimStart('/');
    }
}

/// <summary>
/// Where a hash or file came from, which decides how much trust it earns.
/// Named to avoid colliding with <see cref="ModpackFile.Source"/>.
/// </summary>
public enum HashProvenance
{
    Unknown = 0,

    /// <summary>Asserted by the provider (e.g. CurseForge fileHashes).</summary>
    Provider = 1,

    /// <summary>Computed locally by us (network-published files, downloaded files).</summary>
    LocallyComputed = 2,

    /// <summary>Backed by our own release signature.</summary>
    SignatureVerified = 3,
}
