using System.Diagnostics;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Downloads;
using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Core.Infrastructure.Downloads;

/// <summary>
/// Motor de download local do Core sobre HTTP.
///
/// <para>
/// Lote: pedidos sao agrupados por identidade de conteudo (hash quando existe,
/// URL+tamanho quando nao existe) — o mesmo arquivo em dois caminhos e baixado
/// uma vez e copiado para o segundo. Grupos rodam sob um semaforo de
/// <see cref="DownloadOptions.MaxConcurrency"/>, o que impede 64 sockets
/// simultaneos contra um CDN que vai cortar a conexao.
/// </para>
/// <para>
/// O <c>HttpClient</c> precisa de <c>Timeout = Timeout.InfiniteTimeSpan</c>: os
/// prazos (primeiro byte, estouro, teto absoluto) sao geridos aqui, por arquivo,
/// onde eles significam alguma coisa.
/// </para>
/// </summary>
public sealed class HttpDownloadManager : IDownloadManager
{
    private readonly DownloadRunner _runner;
    private readonly IFileSystem _fileSystem;
    private readonly DownloadOptions _options;
    private readonly ILauncherLog _log;

    public HttpDownloadManager(
        HttpClient httpClient,
        IFileSystem fileSystem,
        IHashVerifier hashVerifier,
        IDownloadCache cache,
        DownloadOptions? options = null,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        ArgumentNullException.ThrowIfNull(cache);

        if (httpClient.Timeout != Timeout.InfiniteTimeSpan)
        {
            // Timeout do HttpClient cortaria o corpo de um arquivo grande no meio
            // do caminho e mascararia como erro de rede um problema de prazo.
            throw new ArgumentException(
                "HttpClient.Timeout deve ser Timeout.InfiniteTimeSpan: o motor gerencia os proprios prazos.",
                nameof(httpClient));
        }

        _fileSystem = fileSystem;
        _options = options ?? new DownloadOptions();
        _log = log ?? NullLauncherLog.Instance;
        _runner = new DownloadRunner(httpClient, fileSystem, hashVerifier, cache, _options, _log);
    }

    public async Task<DownloadBatchResult> DownloadAsync(
        DownloadBatchRequest request,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = Stopwatch.StartNew();
        var tracker = new DownloadProgressTracker(request.Requests, _options, progress);
        var results = new DownloadResultItem?[request.Requests.Count];
        var groups = GroupByContent(request.Requests);
        var maxConcurrency = Math.Max(1, request.MaxConcurrency ?? _options.MaxConcurrency);

        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        using var abortCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Abort so quando o chamador pediu para parar no primeiro erro.
        var abortTokenSource = request.ContinueOnFailure ? null : abortCts;

        tracker.ReportNow();

        var work = groups
            .Select(group => RunGroupAsync(
                group,
                request.Requests,
                results,
                semaphore,
                tracker,
                abortTokenSource,
                cancellationToken))
            .ToList();

        await Task.WhenAll(work).ConfigureAwait(false);
        tracker.ReportNow();

        var items = new List<DownloadResultItem>(request.Requests.Count);
        for (var index = 0; index < request.Requests.Count; index++)
        {
            items.Add(results[index] ?? new DownloadResultItem
            {
                Request = request.Requests[index],
                Outcome = DownloadOutcome.Cancelled,
                ErrorCode = LauncherErrorCode.Cancelled,
                ErrorMessage = "Download nao iniciado.",
            });
        }

        return new DownloadBatchResult
        {
            Items = items,
            BytesTransferred = items.Sum(static item => item.BytesTransferred),
            Elapsed = started.Elapsed,
        };
    }

    public IDownloadTask Start(
        DownloadRequest request,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tracker = new DownloadProgressTracker([request], _options, progress);
        var task = new HttpDownloadTask(request, linkedCts);

        task.Begin(async () =>
        {
            var sink = new TaskSink(task, tracker);
            DownloadResultItem result;
            try
            {
                result = await _runner.RunAsync(request, sink, linkedCts.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                var mapped = LauncherException.From(exception, "download");
                result = new DownloadResultItem
                {
                    Request = request,
                    Outcome = DownloadOutcome.Failed,
                    ErrorCode = mapped.Code,
                    ErrorMessage = mapped.Message,
                };
            }

            tracker.OnFileFinished(
                Accounted(result),
                result.Outcome == DownloadOutcome.Completed ? result.BytesTransferred : 0);
            tracker.ReportNow();
            return result;
        });

        return task;
    }

    private async Task RunGroupAsync(
        IReadOnlyList<int> indices,
        IReadOnlyList<DownloadRequest> requests,
        DownloadResultItem?[] results,
        SemaphoreSlim semaphore,
        DownloadProgressTracker tracker,
        CancellationTokenSource? abortCts,
        CancellationToken cancellationToken)
    {
        // Token efetivo: quando o lote aborta no primeiro erro, o cancelamento
        // precisa chegar aos downloads em voo, nao so aos que ainda comecaram.
        var token = abortCts?.Token ?? cancellationToken;

        try
        {
            await semaphore.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            foreach (var index in indices)
            {
                results[index] = Cancelled(requests[index]);
            }

            return;
        }

        try
        {
            var sink = new BatchSink(tracker);

            foreach (var index in indices)
            {
                if (token.IsCancellationRequested)
                {
                    results[index] = Cancelled(requests[index]);
                    continue;
                }

                var requestItem = requests[index];

                if (results[indices[0]] is null)
                {
                    var primary = await _runner.RunAsync(requestItem, sink, token).ConfigureAwait(false);
                    results[index] = primary;
                    tracker.OnFileFinished(
                        Accounted(primary),
                        primary.Outcome == DownloadOutcome.Completed ? primary.BytesTransferred : 0);

                    if (!primary.Succeeded && abortCts is not null)
                    {
                        abortCts.Cancel();
                    }

                    continue;
                }

                var sibling = await MaterializeSiblingAsync(requestItem, results[indices[0]]!, sink, token)
                    .ConfigureAwait(false);
                results[index] = sibling;
                tracker.OnFileFinished(
                    Accounted(sibling),
                    sibling.Outcome == DownloadOutcome.Completed ? sibling.BytesTransferred : 0);

                if (!sibling.Succeeded && abortCts is not null)
                {
                    abortCts.Cancel();
                }
            }
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// Iguais por conteudo: o primario ja foi provado, entao o irmão e uma copia
    /// byte a byte (nenhuma rede, nenhum hash novo — copia de arquivo verificado
    /// e verificada por transitividade).
    /// </summary>
    private async Task<DownloadResultItem> MaterializeSiblingAsync(
        DownloadRequest request,
        DownloadResultItem primary,
        IDownloadSink sink,
        CancellationToken cancellationToken)
    {
        if (primary.Succeeded)
        {
            if (string.Equals(request.DestinationPath, primary.Request.DestinationPath, StringComparison.Ordinal))
            {
                return primary with
                {
                    Request = request,
                    Outcome = DownloadOutcome.Duplicated,
                    BytesTransferred = 0,
                    ErrorCode = null,
                    ErrorMessage = null,
                };
            }

            try
            {
                var directory = Path.GetDirectoryName(request.DestinationPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    _fileSystem.CreateDirectory(directory);
                }

                _fileSystem.CopyFile(primary.Request.DestinationPath, request.DestinationPath, overwrite: true);
                return new DownloadResultItem
                {
                    Request = request,
                    Outcome = DownloadOutcome.Duplicated,
                };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _log.Warning(
                    "download",
                    $"Copia do agrupamento falhou; baixando individualmente: {exception.Message}");
            }
        }

        return await _runner.RunAsync(request, sink, cancellationToken).ConfigureAwait(false);
    }

    private static List<IReadOnlyList<int>> GroupByContent(IReadOnlyList<DownloadRequest> requests)
    {
        var groups = new List<IReadOnlyList<int>>();
        var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var index = 0; index < requests.Count; index++)
        {
            var key = ContentKey(requests[index]);
            if (indexByKey.TryGetValue(key, out var firstIndex))
            {
                var existing = (List<int>)groups[firstIndex];
                existing.Add(index);
            }
            else
            {
                indexByKey[key] = groups.Count;
                groups.Add(new List<int> { index });
            }
        }

        return groups;
    }

    private static string ContentKey(DownloadRequest request) =>
        request.ExpectedHash is { } hash
            ? $"hash:{hash}"
            : $"url:{request.Url}|size:{request.ExpectedSize}";

    private static long Accounted(DownloadResultItem item) =>
        item.Request.ExpectedSize > 0 ? item.Request.ExpectedSize : item.BytesTransferred;

    private static DownloadResultItem Cancelled(DownloadRequest request) =>
        new()
        {
            Request = request,
            Outcome = DownloadOutcome.Cancelled,
            ErrorCode = LauncherErrorCode.Cancelled,
            ErrorMessage = "Download cancelado.",
        };

    private sealed class BatchSink : IDownloadSink
    {
        private readonly DownloadProgressTracker _tracker;

        public BatchSink(DownloadProgressTracker tracker) => _tracker = tracker;

        public void OnStarted(string displayName) => _tracker.OnFileStarted(displayName);

        public void OnBytes(long bytes) => _tracker.OnBytes(bytes);

        public void OnState(DownloadTaskState state)
        {
            // Lote nao expoe estado por arquivo: o agregado e o progresso.
        }
    }

    private sealed class TaskSink : IDownloadSink
    {
        private readonly HttpDownloadTask _task;
        private readonly DownloadProgressTracker _tracker;

        public TaskSink(HttpDownloadTask task, DownloadProgressTracker tracker)
        {
            _task = task;
            _tracker = tracker;
        }

        public void OnStarted(string displayName) => _tracker.OnFileStarted(displayName);

        public void OnBytes(long bytes) => _task.AddBytes(bytes);

        public void OnState(DownloadTaskState state) => _task.SetState(state);
    }

    private sealed class HttpDownloadTask : IDownloadTask
    {
        private readonly CancellationTokenSource _cts;
        private readonly TaskCompletionSource<DownloadResultItem> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _state = (int)DownloadTaskState.Queued;
        private long _bytesReceived;

        public HttpDownloadTask(DownloadRequest request, CancellationTokenSource cts)
        {
            Request = request;
            _cts = cts;
        }

        public string Id { get; } = Guid.NewGuid().ToString("N");

        public DownloadRequest Request { get; }

        public DownloadTaskState State => (DownloadTaskState)Volatile.Read(ref _state);

        public long BytesReceived => Volatile.Read(ref _bytesReceived);

        public Task<DownloadResultItem> Completion => _completion.Task;

        public CancellationToken Token => _cts.Token;

        public void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ja terminou; cancelar depois e no-op, nao erro.
            }
        }

        public void Begin(Func<Task<DownloadResultItem>> work) => _ = RunAsync(work);

        public void AddBytes(long bytes) => Interlocked.Add(ref _bytesReceived, bytes);

        public void SetState(DownloadTaskState state) => Volatile.Write(ref _state, (int)state);

        private async Task RunAsync(Func<Task<DownloadResultItem>> work)
        {
            DownloadResultItem result;
            try
            {
                result = await work().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                var mapped = LauncherException.From(exception, "download");
                result = new DownloadResultItem
                {
                    Request = Request,
                    Outcome = DownloadOutcome.Failed,
                    ErrorCode = mapped.Code,
                    ErrorMessage = mapped.Message,
                };
            }

            SetState(result.Outcome switch
            {
                DownloadOutcome.Cancelled => DownloadTaskState.Cancelled,
                DownloadOutcome.Failed => DownloadTaskState.Failed,
                _ => DownloadTaskState.Completed,
            });

            _cts.Dispose();
            _completion.TrySetResult(result);
        }
    }
}
