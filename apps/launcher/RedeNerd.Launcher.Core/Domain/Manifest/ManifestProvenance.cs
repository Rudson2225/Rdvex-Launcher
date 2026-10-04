namespace RedeNerd.Launcher.Core.Domain.Manifest;

/// <summary>
/// De onde veio o conteudo desta instancia. Gravado junto do manifest para que
/// update/repair/diagnostico consigam responder "quem publicou isto" sem
/// consultar o backend.
/// </summary>
public sealed record ManifestProvenance
{
    /// <summary>Identificador do provedor ("network", "curseforge", "local").</summary>
    public required string Source { get; init; }

    public required string ProjectId { get; init; }

    public required string VersionId { get; init; }

    public DateTimeOffset InstalledAt { get; init; }

    /// <summary>True quando o manifest veio com assinatura verificavel. Nao implica chave no Core.</summary>
    public bool IsSigned { get; init; }

    public string? KeyId { get; init; }
}
