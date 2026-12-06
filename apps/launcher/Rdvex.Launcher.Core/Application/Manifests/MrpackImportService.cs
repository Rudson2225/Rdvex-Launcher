using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Hashing;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Domain.Paths;

namespace Rdvex.Launcher.Core.Application.Manifests;

/// <summary>
/// Importa um arquivo Modrinth <c>.mrpack</c> (formatVersion 1) para o
/// <see cref="LauncherManifest"/> que o instalador do launcher executa.
///
/// <para>
/// So o <c>modrinth.index.json</c> da raiz e lido: overrides ficam no zip e nao
/// descrevem arquivos baixaveis. O manifesto resultante e validado pelo
/// <see cref="ManifestService"/> e sai com <see cref="LauncherManifest.ContentHash"/>
/// calculado — o importador nunca devolve um manifest que o install recusaria.
/// </para>
/// <para>
/// <b>Limite de hash</b>: o formato .mrpack publica SHA-1 e SHA-512, mas
/// <see cref="ManifestFileEntry"/> nao tem campo SHA-1. Entrada sem SHA-512
/// utilizavel e descartada em vez de entrar sem prova de integridade.
/// </para>
/// </summary>
public static class MrpackImportService
{
    private const string IndexFileName = "modrinth.index.json";
    private const int SupportedFormatVersion = 1;
    private const string InstanceIdPrefix = "mrpack-";

    /// <summary>
    /// Importa o <c>.mrpack</c> em <paramref name="archivePath"/>. O nome do
    /// arquivo vira o nome da instancia quando o index nao declara <c>name</c>.
    /// </summary>
    /// <exception cref="LauncherException">
    /// <see cref="LauncherErrorCode.ManifestNotFound"/> quando o arquivo nao
    /// existe ou nao tem <c>modrinth.index.json</c>; <see cref="LauncherErrorCode.ManifestInvalid"/>
    /// quando o zip ou o index violam o formato.
    /// </exception>
    public static LauncherManifest Import(string archivePath, ManifestService manifests)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(manifests);

        if (!File.Exists(archivePath))
        {
            throw new LauncherException(
                LauncherErrorCode.ManifestNotFound,
                $"Arquivo .mrpack nao encontrado: '{archivePath}'.",
                new Dictionary<string, string> { ["path"] = archivePath });
        }

        using var stream = File.OpenRead(archivePath);
        return Import(stream, Path.GetFileNameWithoutExtension(archivePath), manifests);
    }

    /// <summary>
    /// Importa o <c>.mrpack</c> de <paramref name="archive"/>. O stream precisa
    /// ser legivel e seekable (<see cref="ZipArchive"/>) e permanece aberto.
    /// </summary>
    /// <param name="archive">Zip do .mrpack.</param>
    /// <param name="nameHint">Nome usado quando o index nao declara <c>name</c>.</param>
    /// <param name="manifests">Servico que calcula o ContentHash e valida o resultado.</param>
    /// <exception cref="LauncherException">
    /// <see cref="LauncherErrorCode.ManifestNotFound"/> quando o zip nao tem o
    /// index na raiz; <see cref="LauncherErrorCode.ManifestInvalid"/> quando o
    /// stream, o zip ou o index violam o formato.
    /// </exception>
    public static LauncherManifest Import(Stream archive, string? nameHint, ManifestService manifests)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(manifests);

        if (!archive.CanRead || !archive.CanSeek)
        {
            throw Invalid(
                "O .mrpack precisa vir de um stream legivel e seekable (ZipArchive).",
                new Dictionary<string, string> { ["archive"] = nameHint ?? "stream" });
        }

        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            var index = FindIndex(zip);

            using var indexStream = index.Open();
            using var document = ParseIndex(indexStream, nameHint);
            return BuildManifest(document.RootElement, nameHint, manifests);
        }
        catch (InvalidDataException exception)
        {
            throw new LauncherException(
                LauncherErrorCode.ManifestInvalid,
                $"Arquivo .mrpack invalido: {exception.Message}",
                new Dictionary<string, string> { ["archive"] = nameHint ?? "stream" },
                exception);
        }
    }

    private static ZipArchiveEntry FindIndex(ZipArchive archive)
    {
        foreach (var entry in archive.Entries)
        {
            if (string.Equals(entry.FullName, IndexFileName, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        throw new LauncherException(
            LauncherErrorCode.ManifestNotFound,
            $"Arquivo .mrpack sem '{IndexFileName}' na raiz.",
            new Dictionary<string, string> { ["entry"] = IndexFileName });
    }

    private static JsonDocument ParseIndex(Stream indexStream, string? nameHint)
    {
        try
        {
            return JsonDocument.Parse(indexStream);
        }
        catch (JsonException exception)
        {
            throw new LauncherException(
                LauncherErrorCode.ManifestInvalid,
                $"'{IndexFileName}' ilegivel: {exception.Message}",
                new Dictionary<string, string>
                {
                    ["archive"] = nameHint ?? "stream",
                    ["reason"] = exception.Path ?? string.Empty,
                },
                exception);
        }
    }

    private static LauncherManifest BuildManifest(JsonElement root, string? nameHint, ManifestService manifests)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"'{IndexFileName}' precisa ser um objeto JSON.");
        }

        // So a versao 1 existe hoje. Ler uma versao futura com este mapeamento
        // perderia campos silenciosamente, entao falha alto.
        if (!root.TryGetProperty("formatVersion", out var formatVersion)
            || formatVersion.ValueKind != JsonValueKind.Number
            || !formatVersion.TryGetInt32(out var version)
            || version != SupportedFormatVersion)
        {
            throw Invalid(
                $"Formato .mrpack nao suportado: formatVersion precisa ser {SupportedFormatVersion}.",
                new Dictionary<string, string>
                {
                    ["formatVersion"] = formatVersion.ValueKind == JsonValueKind.Undefined
                        ? "missing"
                        : formatVersion.GetRawText(),
                });
        }

        var dependencies = GetObject(root, "dependencies");
        var minecraftVersion = GetString(dependencies, "minecraft")
            ?? throw Invalid(
                ".mrpack sem dependencia \"minecraft\".",
                new Dictionary<string, string> { ["dependencies"] = "minecraft" });

        var (loader, loaderVersion) = ResolveLoader(dependencies);

        var instanceName = GetString(root, "name") ?? CleanHint(nameHint) ?? "Modpack";
        var versionId = GetString(root, "versionId");
        var files = ReadFiles(root);

        var slug = Slug(instanceName);
        if (slug.Length == 0)
        {
            slug = "modpack";
        }

        var instanceId = BuildInstanceId(slug, instanceName, versionId, files);

        var manifest = new LauncherManifest
        {
            InstanceId = instanceId,
            InstanceName = instanceName,
            MinecraftVersion = minecraftVersion,
            Loader = loader,
            LoaderVersion = loaderVersion,
            JavaMajorVersion = null,
            Files = files,
            Provenance = new ManifestProvenance
            {
                Source = "modrinth",
                // O index nao carrega project id; o slug do nome e o identificador
                // local estavel que sobra (ManifestProvenance exige ProjectId).
                ProjectId = slug,
                VersionId = versionId ?? string.Empty,
                InstalledAt = DateTimeOffset.UtcNow,
                IsSigned = false,
                KeyId = null,
            },
            IsPinned = false,
            LastVerifiedAt = null,
            ContentHash = null,
        };

        var withHash = manifests.WithContentHash(manifest);
        manifests.EnsureValid(withHash);
        return withHash;
    }

    // O spec permite exatamente um loader por pack. Se um pack malformado
    // declarar os dois, fabric vence para manter a conversao deterministica.
    private static (string Loader, string Version) ResolveLoader(JsonElement dependencies)
    {
        var fabric = GetString(dependencies, "fabric-loader");
        if (fabric is not null)
        {
            return ("fabric", fabric);
        }

        var neoforge = GetString(dependencies, "neoforge");
        if (neoforge is not null)
        {
            return ("neoforge", neoforge);
        }

        var declared = dependencies.ValueKind == JsonValueKind.Object
            ? string.Join(',', dependencies.EnumerateObject().Select(static property => property.Name))
            : string.Empty;

        throw Invalid(
            "Loader do .mrpack nao suportado (esperado fabric-loader ou neoforge).",
            new Dictionary<string, string> { ["dependencies"] = declared });
    }

    private static List<ManifestFileEntry> ReadFiles(JsonElement root)
    {
        var files = new List<ManifestFileEntry>();

        if (!root.TryGetProperty("files", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return files;
        }

        foreach (var file in entries.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // "unsupported" significa que o arquivo nao pode ser instalado no cliente.
            if (string.Equals(
                    GetString(GetObject(file, "env"), "client"),
                    "unsupported",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = GetString(file, "path");
            if (path is null || !PathRule.TryNormalize(path, out var normalizedPath, out _))
            {
                continue;
            }

            var url = FirstHttpUrl(file);
            if (url is null)
            {
                continue;
            }

            // shortcut: o .mrpack publica sha1 e sha512, mas o schema do launcher
            // nao tem sha1. Entrada sem sha512 utilizavel e descartada ate o
            // schema ganhar sha1 ou o importador calcular o digest localmente.
            if (!HashAlgorithms.TryNormalizeHex(
                    HashAlgorithmKind.Sha512,
                    GetString(GetObject(file, "hashes"), "sha512"),
                    out var sha512))
            {
                continue;
            }

            files.Add(new ManifestFileEntry
            {
                Path = normalizedPath,
                Url = url,
                Size = GetSize(file),
                Sha512 = sha512,
            });
        }

        return files;
    }

    private static string? FirstHttpUrl(JsonElement file)
    {
        if (!file.TryGetProperty("downloads", out var downloads) || downloads.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var download in downloads.EnumerateArray())
        {
            if (download.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var candidate = download.GetString()?.Trim();
            if (string.IsNullOrEmpty(candidate))
            {
                continue;
            }

            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return candidate;
            }
        }

        return null;
    }

    private static long GetSize(JsonElement file)
    {
        if (!file.TryGetProperty("fileSize", out var size) || size.ValueKind != JsonValueKind.Number)
        {
            return 0;
        }

        return size.TryGetInt64(out var value) ? value : 0;
    }

    // mrpack-{slug}-{8 hex}: deterministico para o mesmo index e sempre valido
    // por InstanceIdRule (o sufixo hex garante que o id nao termina em hifen).
    private static string BuildInstanceId(
        string slug,
        string instanceName,
        string? versionId,
        List<ManifestFileEntry> files)
    {
        var paths = files.Select(static file => file.Path).Order(StringComparer.Ordinal);
        var fingerprint = $"{instanceName}|{versionId ?? string.Empty}|{string.Join('|', paths)}";
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)))[..8];

        var maxSlugLength = InstanceIdRule.MaxLength - InstanceIdPrefix.Length - 1 - digest.Length;
        var trimmedSlug = slug.Length > maxSlugLength ? slug[..maxSlugLength].TrimEnd('-') : slug;
        if (trimmedSlug.Length == 0)
        {
            trimmedSlug = "pack";
        }

        var instanceId = $"{InstanceIdPrefix}{trimmedSlug}-{digest}";
        if (!InstanceIdRule.IsValid(instanceId))
        {
            throw new InvalidOperationException($"InstanceId gerado invalido: '{instanceId}'.");
        }

        return instanceId;
    }

    /// <summary>Slug ASCII: minusculas, alfanumerico e hifens simples, sem hifen nas pontas.</summary>
    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0 && builder[builder.Length - 1] != '-')
            {
                builder.Append('-');
            }
        }

        return builder.ToString().Trim('-');
    }

    private static string? CleanHint(string? nameHint)
    {
        var trimmed = nameHint?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? GetString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static JsonElement GetObject(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out var value)
            || value.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        return value;
    }

    private static LauncherException Invalid(
        string message,
        IReadOnlyDictionary<string, string>? context = null) =>
        new(LauncherErrorCode.ManifestInvalid, message, context);
}
