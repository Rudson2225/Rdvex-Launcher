using System.Security.Cryptography;
using System.Text;
using Rdvex.Domain.Modpacks;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Application.Manifests;

namespace Rdvex.Launcher.Core.Application.Manifests;

/// <summary>
/// Converts a <see cref="ModpackVersion"/> (catalogue model) into a
/// <see cref="LauncherManifest"/> (launcher model) per D-07 through D-17.
///
/// This conversion lives in Launcher.Core.Application.Manifests because it
/// produces LauncherManifest, which is a Launcher.Core domain type.
/// </summary>
public static class ManifestConversion
{
    /// <summary>
    /// Converts a ModpackVersion to a LauncherManifest ready for installation.
    /// </summary>
    /// <param name="version">The modpack version from the catalogue.</param>
    /// <param name="projectName">The display name of the modpack project (from ModpackProject.Name).</param>
    /// <param name="manifestService">Service for canonical serialization and ContentHash computation.</param>
    /// <returns>A validated LauncherManifest with computed ContentHash.</returns>
    public static LauncherManifest ToLauncherManifest(
        ModpackVersion version,
        string projectName,
        ManifestService manifestService)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        ArgumentNullException.ThrowIfNull(manifestService);

        var instanceId = BuildInstanceId(version);
        var instanceName = BuildInstanceName(projectName, version);
        var minecraftVersion = GetMinecraftVersion(version);
        var loader = GetLoader(version);
        var javaMajorVersion = GetJavaMajorVersion(version);
        var files = ConvertFiles(version.Files);
        var provenance = BuildProvenance(version);

        var manifest = new LauncherManifest
        {
            InstanceId = instanceId,
            InstanceName = instanceName,
            MinecraftVersion = minecraftVersion,
            Loader = loader,
            LoaderVersion = version.LoaderVersion,
            JavaMajorVersion = javaMajorVersion,
            Files = files,
            Provenance = provenance,
            IsPinned = false,
            LastVerifiedAt = null,
            ContentHash = null, // Will be computed below
        };

        // Compute and set ContentHash (D-16)
        manifest = manifest with { ContentHash = manifestService.ComputeContentHash(manifest) };

        return manifest;
    }

    /// <summary>
    /// Builds the catalogue-scoped InstanceId per D-08: cat-{source}-{externalProjectId}-{externalVersionId}.
    /// Validates against InstanceIdRule.IsValid.
    /// </summary>
    private static string BuildInstanceId(ModpackVersion version)
    {
        var source = Sanitize(version.ProjectId.Source.ToApiString());
        var projectId = Sanitize(version.ProjectId.ExternalId);
        var versionId = Sanitize(version.ExternalVersionId);

        var instanceId = $"cat-{source}-{projectId}-{versionId}";
        if (instanceId.Length > InstanceIdRule.MaxLength)
        {
            // Stable suffix keeps distinct long IDs distinct and deterministic.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(instanceId));
            var suffix = "-" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
            instanceId = instanceId[..(InstanceIdRule.MaxLength - suffix.Length)].TrimEnd('-') + suffix;
        }

        // Validate per InstanceIdRule (alphanumeric, hyphen, underscore, ≤64 chars)
        if (!InstanceIdRule.IsValid(instanceId))
        {
            throw new InvalidOperationException(
                $"Generated InstanceId '{instanceId}' is invalid per InstanceIdRule. " +
                $"Source: {source}, ProjectId: {projectId}, VersionId: {versionId}");
        }

        return instanceId;
    }

    /// <summary>
    /// Keeps only characters allowed by InstanceIdRule, collapsing replacements
    /// into a single hyphen and never leaving one at either end.
    /// </summary>
    private static string Sanitize(string value)
    {
        var buffer = new char[value.Length];
        var length = 0;

        foreach (var character in value)
        {
            var safe = char.IsAsciiLetterOrDigit(character) || character is '-' or '_'
                ? character
                : '-';

            if (safe == '-' && (length == 0 || buffer[length - 1] == '-'))
            {
                continue; // no leading or duplicated hyphens
            }

            buffer[length++] = safe;
        }

        while (length > 0 && buffer[length - 1] == '-')
        {
            length--; // no trailing hyphen
        }

        return new string(buffer, 0, length);
    }

    /// <summary>
    /// Builds the InstanceName per D-10: "{ModpackName} {VersionName}".
    /// </summary>
    private static string BuildInstanceName(string projectName, ModpackVersion version)
    {
        return $"{projectName} {version.Name}";
    }

    /// <summary>
    /// Gets MinecraftVersion per D-11: first entry from MinecraftVersions[].
    /// </summary>
    private static string GetMinecraftVersion(ModpackVersion version)
    {
        if (version.MinecraftVersions.Count > 0)
        {
            return version.MinecraftVersions[0];
        }

        // Should not happen for valid versions, but return empty string as fallback
        return string.Empty;
    }

    /// <summary>
    /// Gets Loader per D-12: first from Loaders[] mapped to string via ModpackLoader.ToApiString().
    /// Returns "vanilla" if no loaders specified (D-13 discretion).
    /// </summary>
    private static string GetLoader(ModpackVersion version)
    {
        if (version.Loaders.Count > 0)
        {
            return version.Loaders[0].ToApiString();
        }

        return "vanilla";
    }

    /// <summary>
    /// Gets JavaMajorVersion per D-13: from version metadata if available, else null.
    /// </summary>
    private static int? GetJavaMajorVersion(ModpackVersion version)
    {
        // ModpackVersion doesn't currently have a JavaMajorVersion field
        // This would need to come from provider-specific metadata
        // Return null - launcher resolves at install time via JavaRuntimeSelector (D-13)
        return null;
    }

    /// <summary>
    /// Converts ModpackFile[] to ManifestFileEntry[] per D-14.
    /// </summary>
    private static List<ManifestFileEntry> ConvertFiles(IReadOnlyList<ModpackFile> files)
    {
        var entries = new List<ManifestFileEntry>(files.Count);

        foreach (var file in files)
        {
            var normalizedPath = ModpackFile.NormalizePath(file.Path);

            // Select strongest authoritative hash per ManifestFileEntry.StrongestHash logic (D-14)
            var (sha256, sha512) = SelectHashes(file.Hashes);

            var entry = new ManifestFileEntry
            {
                Path = normalizedPath,
                Url = file.DownloadUrl,
                Size = file.Size,
                Sha256 = sha256,
                Sha512 = sha512,
                IsRequired = file.IsRequired,
            };

            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>
    /// Selects the best hashes for ManifestFileEntry:
    /// - Prefer authoritative hashes (FileHash.IsAuthoritative)
    /// - Then prefer strongest algorithm (Sha512 > Sha256)
    /// </summary>
    private static (string? Sha256, string? Sha512) SelectHashes(IReadOnlyList<FileHash> hashes)
    {
        string? sha256 = null;
        string? sha512 = null;

        // First pass: find authoritative hashes
        foreach (var hash in hashes)
        {
            if (!hash.IsAuthoritative)
            {
                continue;
            }

            if (hash.Algorithm == HashAlgorithmKind.Sha512)
            {
                sha512 = hash.Value;
            }
            else if (hash.Algorithm == HashAlgorithmKind.Sha256)
            {
                sha256 = hash.Value;
            }
        }

        // Second pass: if no authoritative hash of a kind, use computed ones
        if (sha512 is null || sha256 is null)
        {
            foreach (var hash in hashes)
            {
                if (hash.IsAuthoritative)
                {
                    continue;
                }

                if (sha512 is null && hash.Algorithm == HashAlgorithmKind.Sha512)
                {
                    sha512 = hash.Value;
                }
                else if (sha256 is null && hash.Algorithm == HashAlgorithmKind.Sha256)
                {
                    sha256 = hash.Value;
                }
            }
        }

        return (sha256, sha512);
    }

    /// <summary>
    /// Builds ManifestProvenance per D-17.
    /// </summary>
    private static ManifestProvenance BuildProvenance(ModpackVersion version)
    {
        return new ManifestProvenance
        {
            Source = version.ProjectId.Source.ToApiString(),
            ProjectId = version.ProjectId.ExternalId,
            VersionId = version.ExternalVersionId,
            InstalledAt = DateTimeOffset.UtcNow,
            IsSigned = false, // Catalogue manifests are not signed
            KeyId = null,
        };
    }
}