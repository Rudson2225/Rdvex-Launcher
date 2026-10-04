using RedeNerd.Launcher.Core.Abstractions.Downloads;

namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>
/// Um download em andamento, exposto para a UI cancelar ou observar sem
/// segurar o resultado na mao. Cancelar mantem o parcial em disco: a proxima
/// execucao retoma (resume) em vez de baixar 4 GB de novo.
/// </summary>
public interface IDownloadTask
{
    string Id { get; }

    DownloadRequest Request { get; }

    DownloadTaskState State { get; }

    long BytesReceived { get; }

    Task<DownloadResultItem> Completion { get; }

    void Cancel();
}

/// <summary>
/// Motor de download local do Core.
///
/// <para>
/// Diferente do DownloadEngine do backend (que planeja a partir de provedores e
/// persiste fila em banco), este motor e o executor de bordo: paralelismo
/// limitado, retry com backoff + jitter, resume por Range, verificacao de hash,
/// cache por conteudo e deduplicacao dentro do lote. Ele nao conhece manifest nem
/// instancia — recebe pedidos prontos.
/// </para>
/// </summary>
public interface IDownloadManager
{
    /// <summary>Executa o lote ate o fim. Progresso por <see cref="DownloadBatchRequest"/> via relatorio do chamador.</summary>
    Task<DownloadBatchResult> DownloadAsync(
        DownloadBatchRequest request,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken cancellationToken);

    /// <summary>Sobe um download isolado, imediatamente observavel e cancelavel.</summary>
    IDownloadTask Start(
        DownloadRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken cancellationToken = default);
}
