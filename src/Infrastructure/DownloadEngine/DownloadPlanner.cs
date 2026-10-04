using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.DownloadEngine;

/// <summary>
/// Plans downloads by converting provider's ModpackVersion into DownloadItems.
/// </summary>
public sealed class DownloadPlanner : IDownloadPlanner
{
    private readonly ILogger<DownloadPlanner> _logger;

    public DownloadPlanner(ILogger<DownloadPlanner> logger)
    {
        _logger = logger;
    }

    public Task<DownloadPlan> CreatePlanAsync(ModpackVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        var items = new List<DownloadItem>();

        foreach (var file in version.Files)
        {
            if (!file.IsRequired && string.IsNullOrWhiteSpace(file.DownloadUrl))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(file.DownloadUrl))
            {
                _logger.LogWarning("File {Path} has no download URL and is marked required", file.Path);
                continue;
            }

            var hashes = new List<FileHash>();
            if (file.Hashes != null)
            {
                foreach (var hash in file.Hashes)
                {
                    hashes.Add(hash);
                }
            }

            if (hashes.Count == 0 && file.StrongestHash != null)
            {
                hashes.Add(file.StrongestHash);
            }

            if (hashes.Count == 0)
            {
                _logger.LogWarning("File {Path} has no hash for verification", file.Path);
            }

            var item = new DownloadItem
            {
                Path = file.Path,
                Url = file.DownloadUrl!,
                Size = file.Size,
                Hashes = hashes,
                Priority = file.IsRequired ? DownloadPriority.Interactive : DownloadPriority.Maintenance,
                Source = ModpackSource.Unknown,
                State = DownloadState.Pending
            };

            items.Add(item);
        }

        items.Sort((a, b) =>
        {
            var priorityCompare = b.Priority.CompareTo(a.Priority);
            return priorityCompare != 0 ? priorityCompare : string.Compare(a.Path, b.Path, StringComparison.Ordinal);
        });

        var plan = new DownloadPlan
        {
            ProjectId = version.ProjectId,
            VersionId = version.ExternalVersionId,
            VersionName = version.Name,
            Items = items
        };

        _logger.LogInformation("Created download plan for modpack {ModpackId} with {Count} items ({TotalSize} bytes)",
            version.ProjectId, items.Count, plan.TotalBytes);

        return Task.FromResult(plan);
    }
}
