using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Hashing;

namespace RedeNerd.Launcher.Core.Abstractions.Downloads;

/// <summary>
/// Um transfer concreto. Nao ha decisao aqui: quem planeja (install/update/
/// repair) ja resolveu URL, destino e hash — o motor so executa e prova.
/// </summary>
public sealed record DownloadRequest
{
    public required string Url { get; init; }

    /// <summary>Caminho final absoluto (ja resolvido pela camada de instancia).</summary>
    public required string DestinationPath { get; init; }

    public long ExpectedSize { get; init; }

    /// <summary>Prova de conteudo. Ausente apenas para recurso que o servidor nao declara hash.</summary>
    public HashValue? ExpectedHash { get; init; }

    /// <summary>Limite de tentativas sobrescrevendo o default do motor. Nulo = default.</summary>
    public int? MaxAttempts { get; init; }

    /// <summary>Nome mostrado na UI (caminho do manifest). Nulo = url.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Fontes alternativas na ordem em que devem ser tentadas.</summary>
    public IReadOnlyList<string> AlternateUrls { get; init; } = [];

    public IEnumerable<string> CandidateUrls()
    {
        yield return Url;
        foreach (var alternate in AlternateUrls)
        {
            if (!string.Equals(alternate, Url, StringComparison.Ordinal))
            {
                yield return alternate;
            }
        }
    }
}

public sealed record DownloadOptions
{
    /// <summary>Downloads simultaneos de um lote. Cada host ainda tem limite proprio interno.</summary>
    public int MaxConcurrency { get; init; } = 4;

    public int BufferSize { get; init; } = 81_920;

    public int DefaultMaxAttempts { get; init; } = 3;

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Janela sem nenhuma leitura antes de dar timeout. Reiniciada a cada chunk
    /// lido: um socket que morre no meio do corpo cai aqui em segundos, em vez
    /// de prender um worker ate o teto absoluto.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Teto total por arquivo — impede um download eterno de ocupar um slot.</summary>
    public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromHours(2);

    public TimeSpan BackoffBaseDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan BackoffMaxDelay { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Peso da media movel exponencial na velocidade (0..1). Maior = mais reativa.</summary>
    public double SpeedSmoothingFactor { get; init; } = 0.3;
}

public enum DownloadOutcome
{
    /// <summary>Baixado, verificado e colocado no destino.</summary>
    Completed = 0,

    /// <summary>Veio do cache local por hash — nenhuma rede.</summary>
    FromCache = 1,

    /// <summary>Destino ja existia com o conteudo correto.</summary>
    AlreadyPresent = 2,

    Failed = 3,

    Cancelled = 4,

    /// <summary>Copia de um pedido irmao do mesmo lote — nenhuma rede envolvida.</summary>
    Duplicated = 5,
}

public enum DownloadTaskState
{
    Queued = 0,
    Running = 1,
    Verifying = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,
}

public sealed record DownloadResultItem
{
    public required DownloadRequest Request { get; init; }

    public required DownloadOutcome Outcome { get; init; }

    public long BytesTransferred { get; init; }

    public LauncherErrorCode? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public int Attempts { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Succeeded => Outcome is DownloadOutcome.Completed
        or DownloadOutcome.FromCache
        or DownloadOutcome.AlreadyPresent;
}

public sealed record DownloadBatchRequest
{
    public required IReadOnlyList<DownloadRequest> Requests { get; init; }

    public int? MaxConcurrency { get; init; }

    /// <summary>Quando falso, o primeiro erro cancela o restante do lote.</summary>
    public bool ContinueOnFailure { get; init; } = true;
}

public sealed record DownloadBatchResult
{
    public required IReadOnlyList<DownloadResultItem> Items { get; init; }

    public long BytesTransferred { get; init; }

    public TimeSpan Elapsed { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int FailedCount => Items.Count(static item => item.Outcome == DownloadOutcome.Failed);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool AllSucceeded => Items.All(static item => item.Succeeded);

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<DownloadResultItem> Failures =>
        Items.Where(static item => !item.Succeeded).ToList();
}

/// <summary>
/// Progresso agregado de um lote. Velocidade e media movel (media aritmetica
/// mente: ela mente com picos); ETA fica nulo ate a estimativa estabilizar.
/// </summary>
public sealed record DownloadProgressReport
{
    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public long BytesCompleted { get; init; }

    public long BytesTotal { get; init; }

    public double BytesPerSecond { get; init; }

    public TimeSpan? EstimatedTimeRemaining { get; init; }

    public string? CurrentFile { get; init; }

    public double Fraction => BytesTotal <= 0 ? 0d : Math.Clamp((double)BytesCompleted / BytesTotal, 0d, 1d);
}
