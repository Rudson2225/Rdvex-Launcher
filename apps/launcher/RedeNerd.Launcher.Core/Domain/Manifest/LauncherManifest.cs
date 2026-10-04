using System.Text.Json.Serialization;

namespace RedeNerd.Launcher.Core.Domain.Manifest;

/// <summary>
/// Manifest deterministico de uma instancia (<c>instance.json</c>).
///
/// <para>
/// Fonte unica de verdade sobre o que deveria estar no disco: verify, repair,
/// update e diagnostico comecam aqui. Duas propriedades tornam isso possivel:
/// </para>
/// <list type="bullet">
/// <item><b>Deterministico</b> — mesmas entradas produzem os mesmos bytes
/// canonicos, entao o <see cref="ContentHash"/> detecta adulteracao ou escrita
/// truncada sem depender de banco de dados.</item>
/// <item><b>Relativo</b> — nenhuma entrada carrega caminho absoluto ou separador
/// de plataforma; a instancia pode ser movida de disco e o manifest continua
/// verdadeiro.</item>
/// </list>
/// </summary>
public sealed record LauncherManifest
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string InstanceId { get; init; }

    public required string InstanceName { get; init; }

    public string MinecraftVersion { get; init; } = string.Empty;

    /// <summary>"vanilla", "fabric", "forge", "neoforge", "quilt".</summary>
    public string Loader { get; init; } = "vanilla";

    public string? LoaderVersion { get; init; }

    /// <summary>Java major exigido pela instancia, quando o publicador declarou.</summary>
    public int? JavaMajorVersion { get; init; }

    public IReadOnlyList<ManifestFileEntry> Files { get; init; } = [];

    public ManifestProvenance? Provenance { get; init; }

    /// <summary>Instancia fixada recusa upgrade silencioso.</summary>
    public bool IsPinned { get; init; }

    public DateTimeOffset? LastVerifiedAt { get; init; }

    /// <summary>
    /// SHA-256 (hex) sobre a serializacao canonica dos demais campos. Nulo ate
    /// o manifest ser gravado/validado.
    /// </summary>
    public string? ContentHash { get; init; }

    [JsonIgnore]
    public long TotalSize => Files.Sum(static file => file.Size);

    [JsonIgnore]
    public int FileCount => Files.Count;

    /// <summary>Procura por caminho canonico (case-sensitive, como o disco em Linux).</summary>
    public ManifestFileEntry? FindFile(string relativePath) =>
        Files.FirstOrDefault(file => string.Equals(file.Path, relativePath, StringComparison.Ordinal));
}
