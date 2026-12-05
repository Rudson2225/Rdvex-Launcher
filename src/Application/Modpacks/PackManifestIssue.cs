namespace Rdvex.Application.Modpacks;

/// <summary>
/// One finding produced by <see cref="PackManifestValidator"/>.
///
/// <para>
/// <see cref="Code"/> is stable and meant for programmatic handling;
/// <see cref="Field"/> uses the JSON name (for example <c>mods[2].sha1</c>) so an
/// editor or UI can point at the exact property; <see cref="Message"/> is the
/// player-safe explanation.
/// </para>
/// </summary>
public sealed record PackManifestIssue
{
    public required string Code { get; init; }

    public required string Message { get; init; }

    public required string Field { get; init; }
}

/// <summary>Stable issue codes used by the pack manifest validator.</summary>
public static class PackManifestIssueCodes
{
    public const string SchemaUnsupported = "pack_manifest.schema_unsupported";
    public const string LoaderMissing = "pack_manifest.loader_missing";
    public const string LoaderUnsupported = "pack_manifest.loader_unsupported";
    public const string LoaderUrlMissing = "pack_manifest.loader_url_missing";
    public const string LoaderUrlInvalid = "pack_manifest.loader_url_invalid";
    public const string LoaderHashMissing = "pack_manifest.loader_hash_missing";
    public const string LoaderHashInvalid = "pack_manifest.loader_hash_invalid";
    public const string LoaderVersionMissing = "pack_manifest.loader_version_missing";
    public const string LoaderHashUnresolved = "pack_manifest.loader_hash_unresolved";
    public const string MinecraftVersionMissing = "pack_manifest.minecraft_version_missing";
    public const string ModsEmpty = "pack_manifest.mods_empty";
    public const string FilePathMissing = "pack_manifest.file_path_missing";
    public const string FileDownloadsMissing = "pack_manifest.file_downloads_missing";
    public const string FileSha1Missing = "pack_manifest.file_sha1_missing";
    public const string ModMissing = "pack_manifest.mod_missing";
    public const string ModNameMissing = "pack_manifest.mod_name_missing";
    public const string ModUrlMissing = "pack_manifest.mod_url_missing";
    public const string ModUrlInvalid = "pack_manifest.mod_url_invalid";
    public const string ModSha1Missing = "pack_manifest.mod_sha1_missing";
    public const string ModSha1Invalid = "pack_manifest.mod_sha1_invalid";
    public const string ModDuplicate = "pack_manifest.mod_duplicate";
}
