using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.DownloadEngine;

/// <summary>
/// Options for the download manager.
/// </summary>
public sealed class DownloadManagerOptions
{
    public static readonly string SectionName = "DownloadEngine:Manager";

    public int MaxConcurrentDownloads { get; set; } = 4;
    public TimeSpan QueuePollInterval { get; set; } = TimeSpan.FromSeconds(2);
    public int MaxRetries { get; set; } = 3;
}

/// <summary>
/// Manages concurrent downloads with bounded workers.
/// </summary>
public sealed class DownloadManager : IDownloadManager, IDisposable
{
    private readonly IDownloadItemStore _store;
    private readonly IDownloader _downloader;
    private readonly DownloadManagerOptions _options;
    private readonly ILogger<DownloadManager> _logger;

    private readonly SemaphoreSlim _workerSemaphore;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentDictionary<string, Task> _activeDownloads = new();

    private readonly ConcurrentDictionary<string, string> _destinationByPath = new(StringComparer.OrdinalIgnoreCase);

    private int _workerStarted;

    public DownloadManager(
        IDownloadItemStore store,
        IDownloader downloader,
        IOptions<DownloadManagerOptions> options,
        ILogger<DownloadManager> logger)
    {
        _store = store;
        _downloader = downloader;
        _options = options.Value;
        _logger = logger;
        _workerSemaphore = new SemaphoreSlim(_options.MaxConcurrentDownloads, _options.MaxConcurrentDownloads);
    }

    public Task StartAsync(int maxConcurrentDownloads, CancellationToken cancellationToken)
    {
        // Called by every DownloadAsync, but the loop is a singleton: spawning one per plan
        // left a permanent loop behind each download, all of them racing for the same queue.
        // It is also bound to the manager's lifetime, not to the caller's token — a cancelled
        // install must not take the queue's workers down with it.
        if (Interlocked.Exchange(ref _workerStarted, 1) == 0)
        {
            _logger.LogInformation("Starting download manager with {MaxWorkers} workers", maxConcurrentDownloads);
            _ = Task.Run(() => WorkerLoopAsync(_shutdownCts.Token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping download manager...");
        var waitTasks = _activeDownloads.Values.ToArray();
        if (waitTasks.Length > 0)
        {
            _logger.LogInformation("Waiting for {Count} active downloads to complete...", waitTasks.Length);
            await Task.WhenAll(waitTasks).WaitAsync(TimeSpan.FromMinutes(2), cancellationToken);
        }
    }

    public async Task PauseAllAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Pausing all downloads...");
        var downloadingItems = await _store.GetByStateAsync(DownloadState.Running, cancellationToken);
        foreach (var item in downloadingItems)
        {
            await _store.PauseAsync(item.Path, cancellationToken);
        }
    }

    public async Task ResumeAllAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Resuming all downloads...");
        var pausedItems = await _store.GetByStateAsync(DownloadState.Paused, cancellationToken);
        foreach (var item in pausedItems)
        {
            await _store.ResumeAsync(item.Path, cancellationToken);
        }
    }

    public async Task<DownloadStatistics> GetStatisticsAsync(CancellationToken cancellationToken)
    {
        var pending = await _store.GetByStateAsync(DownloadState.Pending, cancellationToken);
        var downloading = await _store.GetByStateAsync(DownloadState.Running, cancellationToken);
        var completed = await _store.GetByStateAsync(DownloadState.Completed, cancellationToken);
        var failed = await _store.GetByStateAsync(DownloadState.Failed, cancellationToken);
        var paused = await _store.GetByStateAsync(DownloadState.Paused, cancellationToken);

        return new DownloadStatistics
        {
            PendingCount = pending.Count,
            DownloadingCount = downloading.Count,
            CompletedCount = completed.Count,
            FailedCount = failed.Count,
            PausedCount = paused.Count,
            TotalBytesDownloaded = 0,
            CurrentSpeedBytesPerSecond = 0
        };
    }

    public async Task<bool> DownloadAsync(
        DownloadPlan plan,
        string destinationRoot,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationRoot);

        foreach (var item in plan.Items)
        {
            _destinationByPath[item.Path] = destinationRoot;
        }

        await _store.EnqueueAsync(plan, cancellationToken);
        await StartAsync(_options.MaxConcurrentDownloads, cancellationToken);

        var planPaths = plan.Items.Select(static item => item.Path).ToList();

        while (!AreTerminal(await GetStatesAsync(planPaths, cancellationToken)))
        {
            await Task.Delay(100, cancellationToken);
        }

        var finalStates = await GetStatesAsync(planPaths, cancellationToken);

        return finalStates.All(static state => state == DownloadState.Completed);
    }

    private async Task<IReadOnlyList<DownloadState>> GetStatesAsync(
        List<string> paths,
        CancellationToken cancellationToken)
    {
        var states = new DownloadState[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            var item = await _store.GetAsync(paths[i], cancellationToken);
            states[i] = item?.State ?? DownloadState.Pending;
        }

        return states;
    }

    private static bool AreTerminal(IReadOnlyList<DownloadState> states) =>
        states.All(static state => state is
            DownloadState.Completed or
            DownloadState.Failed or
            DownloadState.Cancelled or
            DownloadState.Paused);

    private async Task WorkerLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // A slot is claimed before the item and held until its transfer finishes, so
                // the queue never runs more downloads at once than the configured worker
                // count, no matter how deep the plan is.
                await _workerSemaphore.WaitAsync(cancellationToken);

                DownloadItem? item;
                try
                {
                    item = await _store.DequeueAsync(cancellationToken);
                }
                catch
                {
                    _workerSemaphore.Release();
                    throw;
                }

                if (item is null)
                {
                    _workerSemaphore.Release();
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                    continue;
                }

                var claimed = item;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ProcessDownloadAsync(claimed, cancellationToken);
                    }
                    finally
                    {
                        _workerSemaphore.Release();
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                // The manager was disposed under a waiting worker.
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in worker loop");
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }
    }

    private async Task ProcessDownloadAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        try
        {
            var destinationRoot = _destinationByPath.TryGetValue(item.Path, out var destination)
                ? destination
                : "/tmp/downloads";

            if (!await _downloader.DownloadAsync(item, destinationRoot, null, cancellationToken))
            {
                await _store.MarkFailedAsync(item.Path, "Download failed", true, CancellationToken.None);
            }
            else
            {
                await _store.MarkCompletedAsync(item.Path, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            await _store.PauseAsync(item.Path, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error downloading {Path}", item.Path);
            await _store.MarkFailedAsync(item.Path, ex.Message, true, CancellationToken.None);
        }
    }

    public void Dispose()
    {
        _shutdownCts.Cancel();
        _workerSemaphore.Dispose();
        _shutdownCts.Dispose();
    }
}