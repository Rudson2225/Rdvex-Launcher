using Rdvex.Domain.Modpacks;

namespace Rdvex.Application.Modpacks;

/// <summary>
/// Validates a <see cref="PackManifestDto"/> against the pack manifest contract.
///
/// <para>
/// The validator returns every issue instead of throwing on the first one, which
/// matches the launcher's <c>ManifestService.Validate</c> pattern: an editor or
/// the publish pipeline can show all problems in one pass. A null manifest is a
/// caller bug and does throw <see cref="ArgumentNullException"/>.
/// </para>
/// <para>
/// Rules are intentionally hard: schema version at least 1, loader limited to
/// Fabric or NeoForge, absolute HTTPS URLs, exact digest lengths and no repeated
/// (url, sha1) pair. Unknown schema versions above the minimum are accepted for
/// forward compatibility; unknown <c>config</c> content is never inspected.
/// </para>
/// </summary>
public static class PackManifestValidator
{
    private const int Sha1HexLength = 40;
    private const int Sha256HexLength = 64;

    public static IReadOnlyList<PackManifestIssue> Validate(PackManifestDto manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var issues = new List<PackManifestIssue>();

        if (manifest.SchemaVersion < PackManifestDto.MinimumSchemaVersion)
        {
            issues.Add(Error(
                PackManifestIssueCodes.SchemaUnsupported,
                $"Versao de schema {manifest.SchemaVersion} nao suportada (minima {PackManifestDto.MinimumSchemaVersion}).",
                "schemaVersion"));
        }

        ValidateLoader(manifest, issues);
        ValidateMods(manifest, issues);

        return issues;
    }

    private static void ValidateLoader(PackManifestDto manifest, List<PackManifestIssue> issues)
    {
        // ModpackLoaders.Parse is the repo's single source of loader aliases and
        // is already case-insensitive; the contract narrows the allowed set to
        // the two loaders the pack pipeline supports.
        var loader = ModpackLoaders.Parse(manifest.PackModLoader);
        if (loader is not (ModpackLoader.Fabric or ModpackLoader.NeoForge))
        {
            if (string.IsNullOrWhiteSpace(manifest.PackModLoader))
            {
                issues.Add(Error(
                    PackManifestIssueCodes.LoaderMissing,
                    "Manifest do pack sem loader (esperado \"fabric\" ou \"neoforge\").",
                    "packModLoader"));
            }
            else
            {
                issues.Add(Error(
                    PackManifestIssueCodes.LoaderUnsupported,
                    $"Loader '{manifest.PackModLoader.Trim()}' nao suportado (use \"fabric\" ou \"neoforge\").",
                    "packModLoader"));
            }
        }

        if (string.IsNullOrWhiteSpace(manifest.PackModLoaderUrl))
        {
            issues.Add(Error(
                PackManifestIssueCodes.LoaderUrlMissing,
                "Manifest do pack sem URL do loader.",
                "packModLoaderURL"));
        }
        else if (!IsAbsoluteHttpsUrl(manifest.PackModLoaderUrl))
        {
            issues.Add(Error(
                PackManifestIssueCodes.LoaderUrlInvalid,
                "URL do loader precisa ser https absoluto.",
                "packModLoaderURL"));
        }

        if (string.IsNullOrWhiteSpace(manifest.PackModLoaderHash))
        {
            issues.Add(Error(
                PackManifestIssueCodes.LoaderHashMissing,
                "Manifest do pack sem hash do loader.",
                "packModLoaderHash"));
        }
        else if (!IsSha1OrSha256Hex(manifest.PackModLoaderHash))
        {
            issues.Add(Error(
                PackManifestIssueCodes.LoaderHashInvalid,
                "Hash do loader precisa ter 40 (SHA-1) ou 64 (SHA-256) caracteres hexadecimais.",
                "packModLoaderHash"));
        }
    }

    private static void ValidateMods(PackManifestDto manifest, List<PackManifestIssue> issues)
    {
        if (manifest.Mods is not { Count: > 0 })
        {
            issues.Add(Error(
                PackManifestIssueCodes.ModsEmpty,
                "Manifest do pack sem mods.",
                "mods"));
            return;
        }

        // Composite key joined by a unit separator: normalizes only case and
        // surrounding whitespace, so two entries that point at the same bytes
        // cannot hide behind cosmetic differences.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < manifest.Mods.Count; index++)
        {
            var mod = manifest.Mods[index];
            var field = $"mods[{index}]";

            if (mod is null)
            {
                issues.Add(Error(PackManifestIssueCodes.ModMissing, "Entrada de mod nula.", field));
                continue;
            }

            if (string.IsNullOrWhiteSpace(mod.Name))
            {
                issues.Add(Error(
                    PackManifestIssueCodes.ModNameMissing,
                    "Mod sem nome.",
                    $"{field}.name"));
            }

            if (string.IsNullOrWhiteSpace(mod.Url))
            {
                issues.Add(Error(
                    PackManifestIssueCodes.ModUrlMissing,
                    "Mod sem URL.",
                    $"{field}.url"));
            }
            else if (!IsAbsoluteHttpsUrl(mod.Url))
            {
                issues.Add(Error(
                    PackManifestIssueCodes.ModUrlInvalid,
                    "URL do mod precisa ser https absoluto.",
                    $"{field}.url"));
            }

            if (string.IsNullOrWhiteSpace(mod.Sha1))
            {
                issues.Add(Error(
                    PackManifestIssueCodes.ModSha1Missing,
                    "Mod sem SHA-1.",
                    $"{field}.sha1"));
            }
            else if (!IsHexOfLength(mod.Sha1, Sha1HexLength))
            {
                issues.Add(Error(
                    PackManifestIssueCodes.ModSha1Invalid,
                    "SHA-1 do mod precisa ter 40 caracteres hexadecimais.",
                    $"{field}.sha1"));
            }

            if (!string.IsNullOrWhiteSpace(mod.Url) && !string.IsNullOrWhiteSpace(mod.Sha1))
            {
                var key = $"{mod.Url.Trim()}\u001f{mod.Sha1.Trim()}";
                if (!seen.Add(key))
                {
                    issues.Add(Error(
                        PackManifestIssueCodes.ModDuplicate,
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

    private static PackManifestIssue Error(string code, string message, string field) =>
        new()
        {
            Code = code,
            Message = message,
            Field = field,
        };
}
