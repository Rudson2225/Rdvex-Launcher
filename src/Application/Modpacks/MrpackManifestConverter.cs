using System.IO.Compression;
using System.Text.Json;
using Rdvex.Domain.Modpacks;
using static Rdvex.Application.Modpacks.PackManifestConversionSupport;

namespace Rdvex.Application.Modpacks;

/// <summary>
/// Converts a Modrinth <c>.mrpack</c> archive into the internal
/// <see cref="PackManifestDto"/>.
///
/// <para>
/// Only <c>modrinth.index.json</c> at the archive root is read; overrides are
/// ignored because the manifest describes downloaded files, not the archive
/// layout. Files with <c>env.client</c> equal to <c>unsupported</c> are skipped:
/// Modrinth uses that value to say the file must not be installed on a client.
/// Files without a download URL or without <c>hashes.sha1</c> are reported and
/// omitted so the manifest never carries a mod the installer cannot verify.
/// </para>
/// <para>
/// The format carries no loader digest, so <see cref="PackManifestDto.PackModLoaderHash"/>
/// is always null and <see cref="PackManifestIssueCodes.LoaderHashUnresolved"/> is
/// reported. A converted manifest therefore fails the hash rule of
/// <see cref="PackManifestValidator"/> until a digest is resolved elsewhere.
/// The pack <c>name</c> is preserved as <c>config.packName</c> because the
/// internal manifest has no top-level name field.
/// </para>
/// </summary>
public static class MrpackManifestConverter
{
    private const string IndexFileName = "modrinth.index.json";
    private const int SupportedFormatVersion = 1;

    /// <summary>Converts the archive at <paramref name="path"/>.</summary>
    public static PackManifestConversionResult Convert(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var stream = File.OpenRead(path);
        return Convert(stream);
    }

    /// <summary>
    /// Converts an archive from <paramref name="stream"/>. The stream is left
    /// open and must be seekable, as <see cref="ZipArchive"/> requires.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The stream is not a valid zip, has no <c>modrinth.index.json</c> at its
    /// root, or declares an unsupported <c>formatVersion</c>.
    /// </exception>
    /// <exception cref="JsonException"><c>modrinth.index.json</c> is malformed.</exception>
    public static PackManifestConversionResult Convert(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var index = FindIndex(archive);

        using var indexStream = index.Open();
        using var document = JsonDocument.Parse(indexStream);
        return Convert(document.RootElement);
    }

    private static PackManifestConversionResult Convert(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{IndexFileName} precisa ser um objeto JSON.");
        }

        // Only version 1 exists today. Reading a newer archive with this mapper
        // would silently drop fields the manifest depends on, so fail loudly.
        if (!root.TryGetProperty("formatVersion", out var formatVersion)
            || formatVersion.ValueKind != JsonValueKind.Number
            || !formatVersion.TryGetInt32(out var version)
            || version != SupportedFormatVersion)
        {
            throw new InvalidDataException(
                $"Formato .mrpack nao suportado: formatVersion precisa ser {SupportedFormatVersion}.");
        }

        var dependencies = GetObject(root, "dependencies");
        var minecraftVersion = GetString(dependencies, "minecraft");
        var packName = GetString(root, "name");
        var (loader, loaderVersion) = ResolveLoader(dependencies);

        var issues = new List<PackManifestIssue>();
        var loaderSupported = loader is ModpackLoader.Fabric or ModpackLoader.NeoForge;
        var loaderId = loaderSupported ? loader.ToApiString() : null;
        var loaderDependency = loader == ModpackLoader.Fabric ? "fabric-loader" : "neoforge";
        string? loaderUrl = null;

        if (!loaderSupported)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.LoaderUnsupported,
                "Loader do .mrpack nao suportado (esperado fabric-loader ou neoforge).",
                "dependencies"));
        }
        else if (loaderVersion is null)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.LoaderVersionMissing,
                $"Dependencia do loader {loaderId} sem versao.",
                $"dependencies.{loaderDependency}"));
        }
        else
        {
            loaderUrl = LoaderUrl(loader, loaderVersion);
        }

        if (loaderSupported)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.LoaderHashUnresolved,
                ".mrpack nao traz hash do loader; packModLoaderHash fica nulo ate o digest ser resolvido.",
                "packModLoaderHash"));
        }

        if (minecraftVersion is null)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.MinecraftVersionMissing,
                ".mrpack sem dependencia \"minecraft\".",
                "dependencies.minecraft"));
        }

        var mods = ReadMods(root, issues);

        var manifest = new PackManifestDto
        {
            SchemaVersion = PackManifestDto.MinimumSchemaVersion,
            PackModLoader = loaderId,
            PackModLoaderUrl = loaderUrl,
            PackModLoaderHash = null,
            Mods = mods,
            Config = CreateConfig(minecraftVersion, loaderSupported ? loaderVersion : null, packName),
        };

        return new PackManifestConversionResult(manifest, issues);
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

        throw new InvalidDataException($"Arquivo .mrpack sem '{IndexFileName}' na raiz.");
    }

    // The mrpack spec allows exactly one loader dependency per pack. Fabric wins
    // if a malformed pack declares both, keeping conversion deterministic.
    private static (ModpackLoader Loader, string? Version) ResolveLoader(JsonElement dependencies)
    {
        var fabric = GetString(dependencies, "fabric-loader");
        if (fabric is not null)
        {
            return (ModpackLoader.Fabric, fabric);
        }

        var neoforge = GetString(dependencies, "neoforge");
        if (neoforge is not null)
        {
            return (ModpackLoader.NeoForge, neoforge);
        }

        return (ModpackLoader.Unknown, null);
    }

    private static List<PackModDto> ReadMods(JsonElement root, List<PackManifestIssue> issues)
    {
        var mods = new List<PackModDto>();

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("files", out var files)
            || files.ValueKind != JsonValueKind.Array)
        {
            return mods;
        }

        var index = 0;
        foreach (var file in files.EnumerateArray())
        {
            var field = $"files[{index}]";
            index++;

            if (file.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (string.Equals(
                    GetString(GetObject(file, "env"), "client"),
                    "unsupported",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = GetString(file, "path");
            if (path is null)
            {
                issues.Add(Issue(
                    PackManifestIssueCodes.FilePathMissing,
                    "Arquivo do .mrpack sem path; entrada ignorada.",
                    $"{field}.path"));
                continue;
            }

            var url = FirstDownloadUrl(file);
            if (url is null)
            {
                issues.Add(Issue(
                    PackManifestIssueCodes.FileDownloadsMissing,
                    "Arquivo do .mrpack sem URL de download; entrada ignorada.",
                    $"{field}.downloads"));
                continue;
            }

            var sha1 = GetString(GetObject(file, "hashes"), "sha1");
            if (sha1 is null)
            {
                issues.Add(Issue(
                    PackManifestIssueCodes.FileSha1Missing,
                    "Arquivo do .mrpack sem hashes.sha1; entrada ignorada.",
                    $"{field}.hashes.sha1"));
                continue;
            }

            mods.Add(new PackModDto
            {
                Name = Path.GetFileName(path),
                Url = url,
                Sha1 = sha1,
            });
        }

        return mods;
    }

    private static string? FirstDownloadUrl(JsonElement file)
    {
        if (file.ValueKind != JsonValueKind.Object
            || !file.TryGetProperty("downloads", out var downloads)
            || downloads.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var download in downloads.EnumerateArray())
        {
            var url = download.ValueKind == JsonValueKind.String ? download.GetString() : null;
            if (!string.IsNullOrWhiteSpace(url))
            {
                return url.Trim();
            }
        }

        return null;
    }
}
