using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Rdvex.Application.Modpacks;

/// <summary>
/// Canonical JSON settings for <see cref="PackManifestDto"/>.
///
/// <para>
/// Deserialization is case-insensitive so publishers and tooling that emit
/// <c>packModLoaderUrl</c> instead of <c>packModLoaderURL</c> are still read
/// correctly, while <see cref="JsonSerializerOptions.PropertyNamingPolicy"/>
/// keeps serialization camelCase like the rest of the API.
/// </para>
/// <para>
/// The options instance is made read-only up front: a shared, mutable options
/// object is cached by <see cref="JsonSerializer"/> and must never change after
/// first use.
/// </para>
/// </summary>
public static class PackManifestJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>
    /// Deserializes a pack manifest. Malformed JSON and a JSON <c>null</c>
    /// document both throw <see cref="JsonException"/>; structural problems are
    /// left to <see cref="PackManifestValidator"/>.
    /// </summary>
    public static PackManifestDto Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        return JsonSerializer.Deserialize<PackManifestDto>(json, Options)
            ?? throw new JsonException("Manifest do pack vazio: o JSON desserializou para null.");
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            // .NET 10 refuses to freeze options without an explicit resolver.
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        options.MakeReadOnly();
        return options;
    }
}
