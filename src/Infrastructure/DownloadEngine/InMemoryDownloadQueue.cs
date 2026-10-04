using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.DownloadEngine;

/// <summary>
/// In-memory download queue with thread-safe operations.
/// </summary>
/// <remarks>
/// For production, this should be backed by a persistent store (EF Core/PostgreSQL)
/// to survive restarts. The interface allows swapping implementations.
/// </summary>
public sealed class InMemoryDownloadQueue : IDownloadItemStore
{
    private readonly ConcurrentDictionary<string, DownloadItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<InMemoryDownloadQueue> _logger;

    public InMemoryDownloadQueue(ILogger<InMemoryDownloadQueue> logger)
    {
        _logger = logger;
    }

    public Task EnqueueAsync(DownloadPlan plan, CancellationToken cancellationToken)
    {
        foreach (var item in plan.Items)
        {
            // The queue is addressed by destination path, and a path is work that has to be
            // done again whenever something new is asked for it: a download that failed, a
            // repair of a file already on disk, and above all an update, where the same path
            // has to land in a different tree. TryAdd kept the earlier Completed state, so
            // the second request was never downloaded and the new tree missed the file.
            if (_items.TryGetValue(item.Path, out var existing) && existing.State == DownloadState.Running)
            {
                // Unreachable while every plan is issued by the single serialized caller of
                // IDownloadManager; loud because a transfer to another destination would be
                // marked complete against this one.
                _logger.LogWarning("Queue: re-queuing {Path} while a transfer is still running", item.Path);
            }

            _items[item.Path] = item with { State = DownloadState.Pending };
        }

        _logger.LogInformation("Enqueued plan for {ModpackId} with {Count} items", plan.ProjectId, plan.Items.Count);
        return Task.CompletedTask;
    }

    public Task<DownloadItem?> DequeueAsync(CancellationToken cancellationToken)
    {
        // Find the highest priority pending item
        var candidates = _items.Values
            .Where(i => i.State == DownloadState.Pending)
            .OrderByDescending(i => i.Priority)
            .ThenBy(i => i.Path, StringComparer.Ordinal)
            .ToList();

        foreach (var item in candidates)
        {
            // Use TryUpdate pattern with a new record (immutable)
            var updated = item with { State = DownloadState.Running };
            if (_items.TryUpdate(item.Path, updated, item))
            {
                _logger.LogDebug("Dequeued item {Path}", item.Path);
                return Task.FromResult<DownloadItem?>(updated);
            }
        }

        return Task.FromResult<DownloadItem?>(null);
    }

    public Task MarkDownloadingAsync(string path, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item))
        {
            var updated = item with { State = DownloadState.Running };
            _items.TryUpdate(path, updated, item);
        }
        return Task.CompletedTask;
    }

    public Task MarkCompletedAsync(string path, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item))
        {
            var updated = item with { State = DownloadState.Completed };
            _items.TryUpdate(path, updated, item);
            _logger.LogDebug("Item {Path} marked completed", path);
        }
        return Task.CompletedTask;
    }

    public Task MarkFailedAsync(string path, string errorMessage, bool isRetryable, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item))
        {
            // Note: DownloadItem is a record, we can't add ErrorMessage/RetryCount directly
            // For now just mark as failed; a production impl would use a wrapper or extended record
            var updated = item with { State = DownloadState.Failed };
            _items.TryUpdate(path, updated, item);
            _logger.LogWarning("Item {Path} marked failed: {Error} (retryable: {Retryable})", path, errorMessage, isRetryable);
        }
        return Task.CompletedTask;
    }

    public Task PauseAsync(string path, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item) && item.State == DownloadState.Running)
        {
            var updated = item with { State = DownloadState.Paused };
            _items.TryUpdate(path, updated, item);
            _logger.LogDebug("Item {Path} paused", path);
        }
        return Task.CompletedTask;
    }

    public Task ResumeAsync(string path, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item) && item.State == DownloadState.Paused)
        {
            var updated = item with { State = DownloadState.Pending };
            _items.TryUpdate(path, updated, item);
            _logger.LogDebug("Item {Path} resumed", path);
        }
        return Task.CompletedTask;
    }

    public Task CancelAsync(string path, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item) && item.State is not (DownloadState.Completed or DownloadState.Cancelled))
        {
            var updated = item with { State = DownloadState.Cancelled };
            _items.TryUpdate(path, updated, item);
            _logger.LogDebug("Item {Path} cancelled", path);
        }
        return Task.CompletedTask;
    }

    public Task RetryAsync(string path, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(path, out var item) && item.State == DownloadState.Failed)
        {
            var updated = item with { State = DownloadState.Pending };
            _items.TryUpdate(path, updated, item);
            _logger.LogDebug("Item {Path} re-queued for retry", path);
        }
        return Task.CompletedTask;
    }

    public Task<DownloadItem?> GetAsync(string path, CancellationToken cancellationToken)
    {
        _items.TryGetValue(path, out var item);
        return Task.FromResult(item);
    }

    public Task<IReadOnlyList<DownloadItem>> GetByPlanAsync(ModpackId planId, CancellationToken cancellationToken)
    {
        // In-memory impl doesn't track plan IDs; return all items for now
        var items = _items.Values.ToList();
        return Task.FromResult<IReadOnlyList<DownloadItem>>(items);
    }

    public Task<IReadOnlyList<DownloadItem>> GetByStateAsync(DownloadState state, CancellationToken cancellationToken)
    {
        var items = _items.Values.Where(i => i.State == state).ToList();
        return Task.FromResult<IReadOnlyList<DownloadItem>>(items);
    }

    public Task ClearCompletedAsync(CancellationToken cancellationToken)
    {
        var completedPaths = _items.Values
            .Where(i => i.State == DownloadState.Completed)
            .Select(i => i.Path)
            .ToList();

        foreach (var path in completedPaths)
        {
            _items.TryRemove(path, out _);
        }

        _logger.LogInformation("Cleared {Count} completed items", completedPaths.Count);
        return Task.CompletedTask;
    }
}