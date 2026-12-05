using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rdvex.Launcher.Core.Domain.Manifest;

/// <summary>
/// Manifest de pack (<c>manifest.json</c>) publicado pelo backend e consumido
/// pelo launcher.
///
/// <para>
/// Espelha o contrato de wire do backend sem depender da camada Application: o
/// launcher referencia apenas <c>src/Domain</c>. Todo escalar e anulavel de
/// proposito — um campo ausente precisa chegar ao validador e virar erro de
/// campo, nao uma <see cref="JsonException"/> opaca do serializador.
/// </para>
/// <para>
/// <see cref="Config"/> fica como JSON cru porque o formato pertence ao
/// publicador: o launcher repassa o conteudo sem interpretar chaves que esta
/// versao desconhece.
/// </para>
/// </summary>
public sealed record PackManifest
{
    /// <summary>Versao de schema mais antiga que este build entende. Versoes novas sao aceitas.</summary>
    public const int MinimumSchemaVersion = 1;

    /// <summary>Versao do schema do manifest. Precisa ser pelo menos <see cref="MinimumSchemaVersion"/>.</summary>
    public int SchemaVersion { get; init; }

    /// <summary>Loader que roda o pack: <c>fabric</c> ou <c>neoforge</c> (case-insensitive).</summary>
    public string? PackModLoader { get; init; }

    /// <summary>URL https absoluta do documento de metadados/bootstrap do loader.</summary>
    [JsonPropertyName("packModLoaderURL")]
    public string? PackModLoaderUrl { get; init; }

    /// <summary>Digest do loader: 40 caracteres hex (SHA-1) ou 64 (SHA-256).</summary>
    public string? PackModLoaderHash { get; init; }

    /// <summary>Arquivos que o pack instala. Precisa ter pelo menos uma entrada.</summary>
    public IReadOnlyList<PackMod> Mods { get; init; } = [];

    /// <summary>Configuracao do publicador, preservada como JSON cru.</summary>
    public JsonElement? Config { get; init; }
}
