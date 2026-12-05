using System.Text.Json;
using Rdvex.Domain.Modpacks;
using static Rdvex.Application.Modpacks.PackManifestConversionSupport;

namespace Rdvex.Application.Modpacks;

/// <summary>
/// Converts a MultiMC/Prism <c>mmc-pack.json</c> into the internal
/// <see cref="PackManifestDto"/>.
///
/// <para>
/// <c>mmc-pack.json</c> only describes the game and loader components, so the
/// converted manifest always has an empty <see cref="PackManifestDto.Mods"/>:
/// the instance's mods live in its <c>mods/</c> folder, not in this file. The
/// file also carries no loader digest, so <see cref="PackManifestDto.PackModLoaderHash"/>
/// is always null and <see cref="PackManifestIssueCodes.LoaderHashUnresolved"/>
/// is reported.
/// </para>
/// </summary>
public static class MmcPackManifestConverter
{
    /// <summary>Converts <c>mmc-pack.json</c> content.</summary>
    /// <exception cref="JsonException"><paramref name="json"/> is malformed.</exception>
    /// <exception cref="InvalidDataException">The JSON root is not an object.</exception>
    public static PackManifestConversionResult Convert(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        using var document = JsonDocument.Parse(json);
        return Convert(document.RootElement);
    }

    /// <summary>
    /// Converts <c>mmc-pack.json</c> from <paramref name="stream"/>. The stream
    /// is left open.
    /// </summary>
    public static PackManifestConversionResult Convert(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var document = JsonDocument.Parse(stream);
        return Convert(document.RootElement);
    }

    private static PackManifestConversionResult Convert(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("mmc-pack.json precisa ser um objeto JSON.");
        }

        var (minecraftVersion, loader, loaderVersion) = ReadComponents(root);

        var issues = new List<PackManifestIssue>();
        var loaderSupported = loader is ModpackLoader.Fabric or ModpackLoader.NeoForge;
        var loaderId = loaderSupported ? loader.ToApiString() : null;
        string? loaderUrl = null;

        if (!loaderSupported)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.LoaderUnsupported,
                "mmc-pack.json sem loader suportado (esperado net.fabricmc.fabric-loader ou net.neoforged).",
                "components"));
        }
        else if (loaderVersion is null)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.LoaderVersionMissing,
                $"Componente do loader {loaderId} sem versao.",
                "components"));
        }
        else
        {
            loaderUrl = LoaderUrl(loader, loaderVersion);
        }

        if (loaderSupported)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.LoaderHashUnresolved,
                "mmc-pack.json nao traz hash do loader; packModLoaderHash fica nulo ate o digest ser resolvido.",
                "packModLoaderHash"));
        }

        if (minecraftVersion is null)
        {
            issues.Add(Issue(
                PackManifestIssueCodes.MinecraftVersionMissing,
                "mmc-pack.json sem componente net.minecraft.",
                "components.net.minecraft"));
        }

        var manifest = new PackManifestDto
        {
            SchemaVersion = PackManifestDto.MinimumSchemaVersion,
            PackModLoader = loaderId,
            PackModLoaderUrl = loaderUrl,
            PackModLoaderHash = null,
            Mods = [],
            Config = CreateConfig(minecraftVersion, loaderSupported ? loaderVersion : null),
        };

        return new PackManifestConversionResult(manifest, issues);
    }

    // MultiMC lists components in no guaranteed order; the first component for
    // each uid wins so a duplicated entry cannot flip the result.
    private static (string? MinecraftVersion, ModpackLoader Loader, string? LoaderVersion) ReadComponents(
        JsonElement root)
    {
        string? minecraftVersion = null;
        var loader = ModpackLoader.Unknown;
        string? loaderVersion = null;

        if (!root.TryGetProperty("components", out var components)
            || components.ValueKind != JsonValueKind.Array)
        {
            return (minecraftVersion, loader, loaderVersion);
        }

        foreach (var component in components.EnumerateArray())
        {
            var uid = GetString(component, "uid");
            var version = GetString(component, "version");

            switch (uid)
            {
                case "net.minecraft" when minecraftVersion is null:
                    minecraftVersion = version;
                    break;
                case "net.fabricmc.fabric-loader" when loader == ModpackLoader.Unknown:
                    loader = ModpackLoader.Fabric;
                    loaderVersion = version;
                    break;
                case "net.neoforged" when loader == ModpackLoader.Unknown:
                    loader = ModpackLoader.NeoForge;
                    loaderVersion = version;
                    break;
                case "org.quiltmc.quilt-loader" when loader == ModpackLoader.Unknown:
                    loader = ModpackLoader.Quilt;
                    loaderVersion = version;
                    break;
            }
        }

        return (minecraftVersion, loader, loaderVersion);
    }
}
