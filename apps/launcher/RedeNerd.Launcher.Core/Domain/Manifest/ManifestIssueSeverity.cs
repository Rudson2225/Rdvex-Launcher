namespace RedeNerd.Launcher.Core.Domain.Manifest;

public enum ManifestIssueSeverity
{
    Warning = 0,
    Error = 1,
}

/// <summary>
/// Um problema encontrado na validacao. Codigo estavel para a UI/diagnostico
/// agrupar; mensagem em portugues para exibir.
/// </summary>
public sealed record ManifestIssue
{
    public required string Code { get; init; }

    public required string Message { get; init; }

    public ManifestIssueSeverity Severity { get; init; } = ManifestIssueSeverity.Error;

    /// <summary>Caminho do arquivo envolvido, quando o problema for de um arquivo.</summary>
    public string? Path { get; init; }
}

/// <summary>Codigos de problema usados pelos validadores do Core.</summary>
public static class ManifestIssueCodes
{
    public const string SchemaUnsupported = "manifest.schema_unsupported";
    public const string InstanceIdInvalid = "manifest.instance_id_invalid";
    public const string InstanceNameMissing = "manifest.instance_name_missing";
    public const string MinecraftVersionMissing = "manifest.minecraft_version_missing";
    public const string FilesEmpty = "manifest.files_empty";
    public const string PathUnsafe = "manifest.path_unsafe";
    public const string PathDuplicate = "manifest.path_duplicate";
    public const string PathProtected = "manifest.path_protected";
    public const string HashMissing = "manifest.hash_missing";
    public const string HashInvalid = "manifest.hash_invalid";
    public const string SizeInvalid = "manifest.size_invalid";
    public const string UrlInvalid = "manifest.url_invalid";
    public const string ContentHashMismatch = "manifest.content_hash_mismatch";
    public const string ContentHashMissing = "manifest.content_hash_missing";
    public const string ContentHashUnverifiable = "manifest.content_hash_unverifiable";
}
