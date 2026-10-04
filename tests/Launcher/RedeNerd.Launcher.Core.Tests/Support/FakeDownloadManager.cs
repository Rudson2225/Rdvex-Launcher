using System.Text;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Downloads;
using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Core.Tests.Support;

/// <summary>
/// Motor de download que grava conteudo de memoria em disco e nunca toca rede.
///
/// <para>
/// Os testes de instancia precisam de duas coisas que um mock nao da: arquivo
/// fisico no destino (o Core verifica hash do que esta em disco) e falha
/// controlada por URL (para exercitar rollback de verdade). Falhar aqui e
/// diferente de "o download nao e chamado": a instalacao roda o caminho inteiro
/// e cai no ponto escolhido.
/// </para>
/// </summary>
internal sealed class FakeDownloadManager(IFileSystem fileSystem) : IDownloadManager
{
    /// <summary>url → conteudo. Presenca significa "o servidor responderia 200".</summary>
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>url → falha simulada (rede fora do ar), mesmo com conteudo em <see cref="Files"/>.</summary>
    public HashSet<string> FailingUrls { get; } = new(StringComparer.Ordinal);

    /// <summary>Ordem das urls pedidas: e assim que o teste prova "baixou so o necessario".</summary>
    public List<string> RequestedUrls { get; } = [];

    public async Task<DownloadBatchResult> DownloadAsync(
        DownloadBatchRequest request,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var items = new List<DownloadResultItem>(request.Requests.Count);
        var bytesTotal = request.Requests.Sum(static item => Math.Max(item.ExpectedSize, 0));
        long bytesDone = 0;
        var completed = 0;

        foreach (var item in request.Requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedUrls.Add(item.Url);

            if (FailingUrls.Contains(item.Url))
            {
                items.Add(Failure(item, LauncherErrorCode.NetworkError, "falha de rede simulada"));
                continue;
            }

            if (!Files.TryGetValue(item.Url, out var content))
            {
                items.Add(Failure(item, LauncherErrorCode.NetworkError, "404 simulado"));
                continue;
            }

            var payload = Encoding.UTF8.GetBytes(content);
            var directory = Path.GetDirectoryName(item.DestinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                fileSystem.CreateDirectory(directory);
            }

            await using (var stream = fileSystem.OpenCreate(item.DestinationPath))
            {
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            }

            bytesDone += payload.Length;
            completed++;

            progress?.Report(new DownloadProgressReport
            {
                FilesCompleted = completed,
                FilesTotal = request.Requests.Count,
                BytesCompleted = bytesDone,
                BytesTotal = bytesTotal,
                CurrentFile = item.DisplayName,
            });

            items.Add(new DownloadResultItem
            {
                Request = item,
                Outcome = DownloadOutcome.Completed,
                BytesTransferred = payload.Length,
            });
        }

        return new DownloadBatchResult
        {
            Items = items,
            BytesTransferred = bytesDone,
            Elapsed = TimeSpan.Zero,
        };
    }

    public IDownloadTask Start(
        DownloadRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("O fake de teste implementa apenas o lote, que e o caminho usado pelos servicos de instancia.");

    private static DownloadResultItem Failure(DownloadRequest request, LauncherErrorCode code, string message) =>
        new()
        {
            Request = request,
            Outcome = DownloadOutcome.Failed,
            ErrorCode = code,
            ErrorMessage = message,
        };
}
