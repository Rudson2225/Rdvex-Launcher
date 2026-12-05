using System.Text.Json;
using Rdvex.Domain.Modpacks;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Application.Manifests;

/// <summary>
/// Leitura e validacao do manifest de pack (<c>manifest.json</c>) no launcher.
///
/// <para>
/// As regras sao as mesmas do validador do backend: schema version minima 1,
/// loader restrito a Fabric/NeoForge, URLs https absolutas, digests com tamanho
/// exato e nenhum par (url, sha1) repetido. A diferenca e o contrato de erro:
/// aqui a falha e um <see cref="LauncherException"/> tipado, com o campo
/// culpado no contexto, pronto para a UI e para o diagnostico.
/// </para>
/// <para>
/// <b>Validacao dura</b>: um manifest que passa daqui pode ser instalado sem o
/// launcher adivinhar nada. <see cref="PackManifest.Config"/> nunca e inspecionado.
/// </para>
/// </summary>
public sealed class PackManifestService
{
    private const int Sha1HexLength = 40;
    private const int Sha256HexLength = 64;

    private readonly IFileSystem _fileSystem;

    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public PackManifestService(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
    }

    /// <summary>Le do disco e valida o manifest de pack em <paramref name="path"/>.</summary>
    /// <exception cref="LauncherException">
    /// <see cref="LauncherErrorCode.ManifestNotFound"/> quando o arquivo nao existe;
    /// <see cref="LauncherErrorCode.ManifestInvalid"/> quando o conteudo viola o contrato.
    /// </exception>
    public PackManifest Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!_fileSystem.FileExists(path))
        {
            throw new LauncherException(
                LauncherErrorCode.ManifestNotFound,
                $"Pack manifest nao encontrado: {path}",
                new Dictionary<string, string> { ["path"] = path });
        }

        string json;
        try
        {
            using var stream = _fileSystem.OpenRead(path);
            using var reader = new StreamReader(stream);
            json = reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw LauncherException.From(exception, $"Ler pack manifest '{path}'");
        }

        return Parse(json, path);
    }

    /// <summary>Interpreta e valida um manifest ja em memoria.</summary>
    /// <exception cref="LauncherException">
    /// <see cref="LauncherErrorCode.ManifestInvalid"/> quando o JSON e ilegivel
    /// ou viola o contrato.
    /// </exception>
    public PackManifest Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return Parse(json, path: null);
    }

    private PackManifest Parse(string json, string? path)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw Invalid("Pack manifest vazio.", path, new Dictionary<string, string>());
        }

        PackManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<PackManifest>(json, _jsonOptions)
                ?? throw Invalid("Pack manifest vazio.", path, new Dictionary<string, string>());
        }
        catch (JsonException exception)
        {
            throw Invalid(
                $"Pack manifest ilegivel: {exception.Message}",
                path,
                new Dictionary<string, string> { ["reason"] = exception.Path ?? string.Empty },
                exception);
        }

        var issues = Validate(manifest);
        if (issues.Count == 0)
        {
            return manifest;
        }

        throw Invalid(
            $"Pack manifest invalido: {string.Join("; ", issues.Select(static issue => issue.Message))}",
            path,
            new Dictionary<string, string>
            {
                ["field"] = issues[0].Field,
                ["errors"] = string.Join(",", issues.Select(static issue => issue.Code)),
            });
    }

    private static List<Issue> Validate(PackManifest manifest)
    {
        var issues = new List<Issue>();

        if (manifest.SchemaVersion < PackManifest.MinimumSchemaVersion)
        {
            issues.Add(new Issue(
                Codes.SchemaUnsupported,
                $"Versao de schema {manifest.SchemaVersion} nao suportada (minima {PackManifest.MinimumSchemaVersion}).",
                "schemaVersion"));
        }

        ValidateLoader(manifest, issues);
        ValidateMods(manifest, issues);

        return issues;
    }

    private static void ValidateLoader(PackManifest manifest, List<Issue> issues)
    {
        // ModpackLoaders.Parse e a fonte unica de aliases do repo e ja ignora
        // caixa e espacos; o contrato do pack estreita para os dois loaders
        // suportados pelo pipeline.
        var loader = ModpackLoaders.Parse(manifest.PackModLoader);
        if (loader is not (ModpackLoader.Fabric or ModpackLoader.NeoForge))
        {
            if (string.IsNullOrWhiteSpace(manifest.PackModLoader))
            {
                issues.Add(new Issue(
                    Codes.LoaderMissing,
                    "Manifest do pack sem loader (esperado \"fabric\" ou \"neoforge\").",
                    "packModLoader"));
            }
            else
            {
                issues.Add(new Issue(
                    Codes.LoaderUnsupported,
                    $"Loader '{manifest.PackModLoader.Trim()}' nao suportado (use \"fabric\" ou \"neoforge\").",
                    "packModLoader"));
            }
        }

        if (string.IsNullOrWhiteSpace(manifest.PackModLoaderUrl))
        {
            issues.Add(new Issue(
                Codes.LoaderUrlMissing,
                "Manifest do pack sem URL do loader.",
                "packModLoaderURL"));
        }
        else if (!IsAbsoluteHttpsUrl(manifest.PackModLoaderUrl))
        {
            issues.Add(new Issue(
                Codes.LoaderUrlInvalid,
                "URL do loader precisa ser https absoluto.",
                "packModLoaderURL"));
        }

        if (string.IsNullOrWhiteSpace(manifest.PackModLoaderHash))
        {
            issues.Add(new Issue(
                Codes.LoaderHashMissing,
                "Manifest do pack sem hash do loader.",
                "packModLoaderHash"));
        }
        else if (!IsSha1OrSha256Hex(manifest.PackModLoaderHash))
        {
            issues.Add(new Issue(
                Codes.LoaderHashInvalid,
                "Hash do loader precisa ter 40 (SHA-1) ou 64 (SHA-256) caracteres hexadecimais.",
                "packModLoaderHash"));
        }
    }

    private static void ValidateMods(PackManifest manifest, List<Issue> issues)
    {
        if (manifest.Mods is not { Count: > 0 })
        {
            issues.Add(new Issue(Codes.ModsEmpty, "Manifest do pack sem mods.", "mods"));
            return;
        }

        // Chave composta com separador de unidade: normaliza apenas caixa e
        // espacos nas pontas, para duas entradas que apontam para os mesmos
        // bytes nao se esconderem atras de diferenca cosmetica.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < manifest.Mods.Count; index++)
        {
            var mod = manifest.Mods[index];
            var field = $"mods[{index}]";

            if (mod is null)
            {
                issues.Add(new Issue(Codes.ModMissing, "Entrada de mod nula.", field));
                continue;
            }

            if (string.IsNullOrWhiteSpace(mod.Name))
            {
                issues.Add(new Issue(Codes.ModNameMissing, "Mod sem nome.", $"{field}.name"));
            }

            if (string.IsNullOrWhiteSpace(mod.Url))
            {
                issues.Add(new Issue(Codes.ModUrlMissing, "Mod sem URL.", $"{field}.url"));
            }
            else if (!IsAbsoluteHttpsUrl(mod.Url))
            {
                issues.Add(new Issue(Codes.ModUrlInvalid, "URL do mod precisa ser https absoluto.", $"{field}.url"));
            }

            if (string.IsNullOrWhiteSpace(mod.Sha1))
            {
                issues.Add(new Issue(Codes.ModSha1Missing, "Mod sem SHA-1.", $"{field}.sha1"));
            }
            else if (!IsHexOfLength(mod.Sha1, Sha1HexLength))
            {
                issues.Add(new Issue(
                    Codes.ModSha1Invalid,
                    "SHA-1 do mod precisa ter 40 caracteres hexadecimais.",
                    $"{field}.sha1"));
            }

            if (!string.IsNullOrWhiteSpace(mod.Url) && !string.IsNullOrWhiteSpace(mod.Sha1))
            {
                var key = $"{mod.Url.Trim()}\u001f{mod.Sha1.Trim()}";
                if (!seen.Add(key))
                {
                    issues.Add(new Issue(
                        Codes.ModDuplicate,
                        "Mod duplicado: mesma URL e mesmo SHA-1 de uma entrada anterior.",
                        field));
                }
            }
        }
    }

    private static bool IsAbsoluteHttpsUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrEmpty(uri.Host);

    private static bool IsSha1OrSha256Hex(string value) =>
        IsHexOfLength(value, Sha1HexLength) || IsHexOfLength(value, Sha256HexLength);

    private static bool IsHexOfLength(string value, int length)
    {
        var trimmed = value.Trim();
        return trimmed.Length == length && trimmed.All(char.IsAsciiHexDigit);
    }

    private static LauncherException Invalid(
        string message,
        string? path,
        Dictionary<string, string> context,
        Exception? innerException = null)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            context["path"] = path;
        }

        return new LauncherException(LauncherErrorCode.ManifestInvalid, message, context, innerException);
    }

    /// <summary>Problema encontrado na validacao: codigo estavel, mensagem e campo JSON.</summary>
    private readonly record struct Issue(string Code, string Message, string Field);

    /// <summary>Codigos estaveis, identicos aos do validador do backend para o mesmo contrato.</summary>
    private static class Codes
    {
        public const string SchemaUnsupported = "pack_manifest.schema_unsupported";
        public const string LoaderMissing = "pack_manifest.loader_missing";
        public const string LoaderUnsupported = "pack_manifest.loader_unsupported";
        public const string LoaderUrlMissing = "pack_manifest.loader_url_missing";
        public const string LoaderUrlInvalid = "pack_manifest.loader_url_invalid";
        public const string LoaderHashMissing = "pack_manifest.loader_hash_missing";
        public const string LoaderHashInvalid = "pack_manifest.loader_hash_invalid";
        public const string ModsEmpty = "pack_manifest.mods_empty";
        public const string ModMissing = "pack_manifest.mod_missing";
        public const string ModNameMissing = "pack_manifest.mod_name_missing";
        public const string ModUrlMissing = "pack_manifest.mod_url_missing";
        public const string ModUrlInvalid = "pack_manifest.mod_url_invalid";
        public const string ModSha1Missing = "pack_manifest.mod_sha1_missing";
        public const string ModSha1Invalid = "pack_manifest.mod_sha1_invalid";
        public const string ModDuplicate = "pack_manifest.mod_duplicate";
    }
}
