using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rdvex.Application.Modpacks;

/// <summary>
/// Wire contract of a pack manifest (<c>manifest.json</c>) served by the backend
/// and consumed by the launcher.
///
/// <para>
/// Every scalar is nullable on purpose: a missing property must reach
/// <see cref="PackManifestValidator"/> and become a structured, field-level
/// issue, not an opaque <see cref="JsonException"/> from the serializer.
/// </para>
/// <para>
/// <see cref="Config"/> stays raw JSON because the publisher owns that shape.
/// The backend forwards it untouched and must not reject keys this build has
/// never heard of.
/// </para>
/// </summary>
public sealed record PackManifestDto
{
    /// <summary>Oldest schema version this build understands. Newer versions are accepted.</summary>
    public const int MinimumSchemaVersion = 1;

    /// <summary>Manifest schema version. Must be at least <see cref="MinimumSchemaVersion"/>.</summary>
    public int SchemaVersion { get; init; }

    /// <summary>Loader that runs the pack: <c>fabric</c> or <c>neoforge</c> (case-insensitive).</summary>
    public string? PackModLoader { get; init; }

    /// <summary>Absolute HTTPS URL of the loader metadata/bootstrap document.</summary>
    [JsonPropertyName("packModLoaderURL")]
    public string? PackModLoaderUrl { get; init; }

    /// <summary>Loader digest: 40 hex characters (SHA-1) or 64 hex characters (SHA-256).</summary>
    public string? PackModLoaderHash { get; init; }

    /// <summary>Files the pack installs. Must contain at least one entry.</summary>
    public IReadOnlyList<PackModDto> Mods { get; init; } = [];

    /// <summary>Publisher-owned configuration, preserved as raw JSON.</summary>
    public JsonElement? Config { get; init; }
}
