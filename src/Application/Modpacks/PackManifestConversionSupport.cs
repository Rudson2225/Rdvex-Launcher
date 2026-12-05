using System.Text.Json;
using Rdvex.Domain.Modpacks;

namespace Rdvex.Application.Modpacks;

/// <summary>
/// Mapping shared by the external-format converters: the <c>config</c> shape
/// and the canonical offline loader URLs. Keeping both here stops the mrpack
/// and mmcpack converters from drifting apart.
/// </summary>
internal static class PackManifestConversionSupport
{
    /// <summary>
    /// Builds the publisher-facing <c>config</c> object with stable keys. Null
    /// values are omitted so a missing component stays visibly absent.
    /// </summary>
    internal static JsonElement CreateConfig(
        string? minecraftVersion,
        string? loaderVersion,
        string? packName = null) =>
        JsonSerializer.SerializeToElement(
            new
            {
                packName,
                minecraftVersion,
                loaderVersion,
            },
            PackManifestJson.Options);

    /// <summary>
    /// Canonical loader URL that can be resolved without network access.
    /// Returns null for loaders this pipeline does not support.
    /// </summary>
    internal static string? LoaderUrl(ModpackLoader loader, string loaderVersion)
    {
        var version = Uri.EscapeDataString(loaderVersion);
        return loader switch
        {
            ModpackLoader.Fabric =>
                $"https://meta.fabricmc.net/v2/versions/loader/{version}",
            ModpackLoader.NeoForge =>
                $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar",
            _ => null,
        };
    }

    /// <summary>Reads a trimmed string property, treating blank as missing.</summary>
    internal static string? GetString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Reads an object property, or an undefined element when absent.</summary>
    internal static JsonElement GetObject(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out var value)
            || value.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        return value;
    }

    internal static PackManifestIssue Issue(string code, string message, string field) =>
        new()
        {
            Code = code,
            Message = message,
            Field = field,
        };
}
