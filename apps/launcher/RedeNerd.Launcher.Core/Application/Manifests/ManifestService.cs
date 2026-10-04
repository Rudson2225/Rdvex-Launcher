using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Hashing;
using RedeNerd.Launcher.Core.Domain.Instances;
using RedeNerd.Launcher.Core.Domain.Manifest;
using RedeNerd.Launcher.Core.Domain.Paths;

namespace RedeNerd.Launcher.Core.Application.Manifests;

/// <summary>
/// Manifest: leitura, gravacao canonica, validacao e diff.
///
/// <para>
/// <b>Determinismo</b>: os bytes canonicos sao a serializacao com arquivos
/// ordenados por caminho e propriedades em ordem fixa, sem indentacao. O
/// <see cref="LauncherManifest.ContentHash"/> (SHA-256) e calculado sobre esses
/// bytes — entao dois manifests com o mesmo conteudo tem o mesmo hash, mesmo
/// que o arquivo em disco tenha sido reformatado ou reescrito por outra versao
/// do launcher.
/// </para>
/// <para>
/// <b>Validacao e dura</b>: caminho fora da forma canonica, hash faltando,
/// entrada sob <c>saves/</c> ou URL sem prova de integridade sao erros, nao
/// avisos. Um manifest que passa aqui e um manifest que um installer pode
/// executar sem adivinhar nada.
/// </para>
/// </summary>
public sealed class ManifestService
{
    private readonly JsonSerializerOptions _storageOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly JsonSerializerOptions _canonicalOptions;

    public ManifestService()
    {
        _canonicalOptions = new JsonSerializerOptions(_storageOptions)
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
    }

    public LauncherManifest Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        try
        {
            var manifest = JsonSerializer.Deserialize<LauncherManifest>(json, _storageOptions)
                ?? throw new LauncherException(
                    LauncherErrorCode.ManifestInvalid,
                    "Manifest vazio.");

            return manifest;
        }
        catch (LauncherException)
        {
            throw;
        }
        catch (JsonException exception)
        {
            throw new LauncherException(
                LauncherErrorCode.ManifestInvalid,
                $"Manifest ilegivel: {exception.Message}",
                new Dictionary<string, string> { ["reason"] = exception.Path ?? string.Empty },
                exception);
        }
    }

    /// <summary>Gravacao em disco: indentado para humano, mas sempre canonico em ordem.</summary>
    public string Serialize(LauncherManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(Canonicalize(manifest), _storageOptions);
    }

    /// <summary>Fonte do ContentHash: bytes identicos para conteudo identico.</summary>
    public string SerializeCanonical(LauncherManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(Canonicalize(manifest), _canonicalOptions);
    }

    public string ComputeContentHash(LauncherManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var canonical = SerializeCanonical(manifest with { ContentHash = null });
        var bytes = Encoding.UTF8.GetBytes(canonical);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public LauncherManifest WithContentHash(LauncherManifest manifest) =>
        manifest with { ContentHash = ComputeContentHash(manifest) };

    /// <summary>
    /// O ContentHash gravado bate com o corpo atual? Manifest sem hash nao e
    /// "invalido" — e "nao verificavel"; quem exige integridade passa
    /// <c>requireContentHash</c> na validacao.
    /// </summary>
    public bool VerifyContentHash(LauncherManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(manifest.ContentHash))
        {
            return false;
        }

        return string.Equals(manifest.ContentHash, ComputeContentHash(manifest), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ordena arquivos por caminho: pre-requisito de bytes identicos.</summary>
    public static LauncherManifest Canonicalize(LauncherManifest manifest) =>
        manifest with
        {
            Files = [.. manifest.Files.OrderBy(static file => file.Path, StringComparer.Ordinal)],
        };

    public IReadOnlyList<ManifestIssue> Validate(LauncherManifest manifest, bool requireContentHash = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var issues = new List<ManifestIssue>();

        void Error(string code, string message, string? path = null) =>
            issues.Add(new ManifestIssue { Code = code, Message = message, Path = path });

        void Warning(string code, string message, string? path = null) =>
            issues.Add(new ManifestIssue
            {
                Code = code,
                Message = message,
                Path = path,
                Severity = ManifestIssueSeverity.Warning,
            });

        if (manifest.SchemaVersion is < 1 or > LauncherManifest.CurrentSchemaVersion)
        {
            Error(
                ManifestIssueCodes.SchemaUnsupported,
                $"Versao de schema {manifest.SchemaVersion} nao suportada (maxima {LauncherManifest.CurrentSchemaVersion}).");
        }

        if (!InstanceIdRule.IsValid(manifest.InstanceId))
        {
            Error(ManifestIssueCodes.InstanceIdInvalid, $"Identificador de instancia invalido: '{manifest.InstanceId}'.");
        }

        if (string.IsNullOrWhiteSpace(manifest.InstanceName))
        {
            Error(ManifestIssueCodes.InstanceNameMissing, "Instancia sem nome.");
        }

        if (string.IsNullOrWhiteSpace(manifest.MinecraftVersion))
        {
            Error(ManifestIssueCodes.MinecraftVersionMissing, "Manifest sem versao do Minecraft.");
        }

        if (manifest.Files.Count == 0)
        {
            Error(ManifestIssueCodes.FilesEmpty, "Manifest sem arquivos.");
        }

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!PathRule.TryNormalize(file.Path, out var normalized, out var reason))
            {
                Error(ManifestIssueCodes.PathUnsafe, $"Caminho invalido: {reason}", file.Path);
                continue;
            }

            if (!string.Equals(normalized, file.Path, StringComparison.Ordinal))
            {
                Error(
                    ManifestIssueCodes.PathUnsafe,
                    "Caminho nao esta na forma canonica (use '/' e comeco relativo).",
                    file.Path);
                continue;
            }

            if (!seenPaths.Add(normalized))
            {
                Error(ManifestIssueCodes.PathDuplicate, "Caminho duplicado no manifest.", normalized);
            }

            if (ProtectedPaths.IsProtected(normalized))
            {
                Error(
                    ManifestIssueCodes.PathProtected,
                    "Manifest nao pode declarar arquivo sob uma pasta protegida (saves, screenshots, logs, .rn, instance.json).",
                    normalized);
            }

            if (file.Size < 0)
            {
                Error(ManifestIssueCodes.SizeInvalid, "Tamanho negativo.", normalized);
            }

            var hasUrl = !string.IsNullOrWhiteSpace(file.Url);
            if (hasUrl && !IsHttpUrl(file.Url!))
            {
                Error(ManifestIssueCodes.UrlInvalid, "URL precisa ser http(s) absoluto.", normalized);
            }

            var sha256Valid = HashAlgorithms.IsValidHex(HashAlgorithmKind.Sha256, file.Sha256);
            var sha512Valid = HashAlgorithms.IsValidHex(HashAlgorithmKind.Sha512, file.Sha512);

            if (file.Sha256 is not null && !sha256Valid)
            {
                Error(ManifestIssueCodes.HashInvalid, "SHA-256 invalido (esperado 64 caracteres hex).", normalized);
            }

            if (file.Sha512 is not null && !sha512Valid)
            {
                Error(ManifestIssueCodes.HashInvalid, "SHA-512 invalido (esperado 128 caracteres hex).", normalized);
            }

            if (hasUrl && !sha256Valid && !sha512Valid)
            {
                Error(
                    ManifestIssueCodes.HashMissing,
                    "Arquivo remoto sem hash: o Core nao instala conteudo sem prova de integridade.",
                    normalized);
            }

            if (!hasUrl && !sha256Valid && !sha512Valid)
            {
                Warning(
                    ManifestIssueCodes.HashMissing,
                    "Arquivo local sem hash: nao podera ser verificado nem reparado.",
                    normalized);
            }
        }

        if (requireContentHash && string.IsNullOrWhiteSpace(manifest.ContentHash))
        {
            Error(ManifestIssueCodes.ContentHashMissing, "Manifest sem ContentHash.");
        }
        else if (!string.IsNullOrWhiteSpace(manifest.ContentHash) && !VerifyContentHash(manifest))
        {
            Error(ManifestIssueCodes.ContentHashMismatch, "ContentHash nao corresponde ao corpo do manifest.");
        }

        return issues;
    }

    /// <summary>Valida e, havendo erro, falha com um <see cref="LauncherException"/> tipado.</summary>
    public void EnsureValid(LauncherManifest manifest, bool requireContentHash = false)
    {
        var issues = Validate(manifest, requireContentHash);
        var errors = issues.Where(static issue => issue.Severity == ManifestIssueSeverity.Error).ToList();
        if (errors.Count == 0)
        {
            return;
        }

        throw new LauncherException(
            LauncherErrorCode.ManifestInvalid,
            $"Manifest invalido: {string.Join("; ", errors.Select(static issue => issue.Message))}",
            new Dictionary<string, string>
            {
                ["instanceId"] = manifest.InstanceId,
                ["errors"] = string.Join(",", errors.Select(static issue => issue.Code)),
            });
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
