using RedeNerd.Launcher.Core.Domain.Events;

namespace RedeNerd.Launcher.Core.Application.Instances;

public enum FileVerificationVerdict
{
    /// <summary>Existe, tamanho e hash batem.</summary>
    Ok = 0,

    /// <summary>Ausente no disco.</summary>
    Missing = 1,

    /// <summary>Existe mas o tamanho difere do manifest.</summary>
    SizeMismatch = 2,

    /// <summary>Existe, tamanho bate, hash nao.</summary>
    HashMismatch = 3,

    /// <summary>Nao foi possivel ler (permissao, midia).</summary>
    Unreadable = 4,

    /// <summary>Nao verificado de proposito (arquivo opcional ausente ou pasta protegida).</summary>
    Skipped = 5,
}

public sealed record InstanceFileVerification
{
    public required string Path { get; init; }

    public required FileVerificationVerdict Verdict { get; init; }

    public long ActualSize { get; init; }

    public long ExpectedSize { get; init; }

    public string? Detail { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsRepair =>
        Verdict is FileVerificationVerdict.Missing
            or FileVerificationVerdict.SizeMismatch
            or FileVerificationVerdict.HashMismatch
            or FileVerificationVerdict.Unreadable;
}

/// <summary>
/// O que o disco diz sobre a instancia. Verificar nao muda nada: o relatorio e
/// insumo de repair, diagnostico e da UI — a decisao e de outro servico.
/// </summary>
public sealed record InstanceVerificationReport
{
    public required string InstanceId { get; init; }

    public IReadOnlyList<InstanceFileVerification> Files { get; init; } = [];

    /// <summary>Arquivos no disco que o manifest nao declara (so quando pedido explicitamente).</summary>
    public IReadOnlyList<string> UnexpectedFiles { get; init; } = [];

    public IReadOnlyList<string> Problems { get; init; } = [];

    public bool IsManifestReadable { get; init; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public int CheckedCount => Files.Count(static file => file.Verdict != FileVerificationVerdict.Skipped);

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<InstanceFileVerification> Missing =>
        Files.Where(static file => file.Verdict == FileVerificationVerdict.Missing);

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<InstanceFileVerification> Broken =>
        Files.Where(static file => file.NeedsRepair);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsHealthy => IsManifestReadable && Problems.Count == 0 && Files.All(static file => !file.NeedsRepair);

    [System.Text.Json.Serialization.JsonIgnore]
    public int RepairableCount => Files.Count(static file => file.NeedsRepair);

    public bool HasRepairableWork => Files.Any(static file => file.NeedsRepair);
}

public sealed record VerificationOptions
{
    /// <summary>
    /// Quando falso, so tamanho e existencia: rapido para a UI. Quando true,
    /// hash integral — e o que repair usa para decidir o minimo a baixar.
    /// </summary>
    public bool VerifyHashes { get; init; } = true;

    /// <summary>Varre o disco procurando arquivos fora do manifest. Custa IO; desligado por padrao.</summary>
    public bool ComputeUnexpectedFiles { get; init; }
}

public sealed record RepairResult
{
    public required string InstanceId { get; init; }

    public int RepairedFileCount { get; init; }

    /// <summary>Arquivos que precisariam de reparo mas nao tem URL de origem (fornecidos pelo usuario).</summary>
    public IReadOnlyList<string> UnrepairablePaths { get; init; } = [];

    public InstanceVerificationReport? FinalReport { get; init; }

    public bool Changed => RepairedFileCount > 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsHealthy => FinalReport?.IsHealthy ?? Changed;
}
