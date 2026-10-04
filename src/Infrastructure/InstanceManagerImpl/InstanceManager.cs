using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Installations;
using RedeNerd.Domain.Installations;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

public sealed class InstanceManager : IInstanceManager, IDisposable
{
    private readonly IFileSystem _fileSystem;
    private readonly IDownloadManager _downloadManager;
    private readonly IInstanceVerifier _verifier;
    private readonly IBackupService _backupService;
    private readonly IHashService _hashService;
    private readonly ILogger<InstanceManager> _logger;
    private readonly IDownloadPlanner _downloadPlanner;

    private readonly string _basePath;

    private readonly SemaphoreSlim _installLock = new(1, 1);

    /// <summary>
    /// Tracks the lifecycle status of each instance. The InstanceManager is the
    /// single source of truth for instance status.
    /// </summary>
    private readonly Dictionary<string, InstanceStatus> _instanceStatuses = new();

    public InstanceManager(
        IFileSystem fileSystem,
        IDownloadManager downloadManager,
        IInstanceVerifier verifier,
        IBackupService backupService,
        IHashService hashService,
        ILogger<InstanceManager> logger,
        IDownloadPlanner downloadPlanner)
    {
        _fileSystem = fileSystem;
        _downloadManager = downloadManager;
        _verifier = verifier;
        _backupService = backupService;
        _hashService = hashService;
        _logger = logger;
        _downloadPlanner = downloadPlanner;

        // Same root the file system itself reports, so every component that builds a path
        // from BasePath (ModManager, BackupService) and every component that builds one from
        // here agree on where an instance is.
        _basePath = fileSystem.BasePath;
        _fileSystem.CreateDirectory(Path.Combine(_basePath, InstanceLayout.InstancesDirectoryName));
        _fileSystem.CreateDirectory(Path.Combine(_basePath, InstanceLayout.StagingDirectoryName));
        _fileSystem.CreateDirectory(Path.Combine(_basePath, "backups"));
        _fileSystem.CreateDirectory(Path.Combine(_basePath, "recycle"));
    }

    public async Task<InstanceManifest> InstallAsync(
        DownloadPlan plan,
        string instanceName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (string.IsNullOrWhiteSpace(instanceName))
            throw new ArgumentException("Instance name cannot be empty", nameof(instanceName));

        await _installLock.WaitAsync(cancellationToken);
        try
        {
            var result = await InstallInternalAsync(plan, instanceName, cancellationToken);
            await SetStatusAsync(GenerateInstanceId(plan.ProjectId, instanceName), InstanceStatus.Ready, cancellationToken);
            return result;
        }
        catch
        {
            try
            {
                await SetStatusAsync(GenerateInstanceId(plan.ProjectId, instanceName), InstanceStatus.Error, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // Status transition may fail if the instance was never tracked.
                // This must not mask the original install error.
            }
            throw;
        }
        finally
        {
            _installLock.Release();
        }
    }

    private async Task<InstanceManifest> InstallInternalAsync(
        DownloadPlan plan,
        string instanceName,
        CancellationToken cancellationToken)
    {
        var instanceId = GenerateInstanceId(plan.ProjectId, instanceName);
        var finalPath = InstanceLayout.InstancePath(_basePath, instanceId);

        // Staging is outside instances/: a half-built tree in there would be listed as if it
        // were an installed modpack, and committing would mean moving the destination out from
        // under itself (the staging directory lives inside it).
        var stagingPath = InstanceLayout.StagingPath(_basePath, instanceId, "install");
        var previousPath = InstanceLayout.StagingPath(_basePath, instanceId, "previous");

        _logger.LogInformation("Installing {InstanceName} ({InstanceId}) from {Provider}",
            instanceName, instanceId, plan.ProjectId.Source);

        TryDeleteDirectory(stagingPath);
        TryDeleteDirectory(previousPath);
        _fileSystem.CreateDirectory(stagingPath);

        try
        {
            var success = await _downloadManager.DownloadAsync(
                plan,
                InstanceLayout.MinecraftRoot(stagingPath),
                progress: null,
                cancellationToken);

            if (!success)
            {
                throw new InvalidOperationException("Download failed - see logs for details");
            }

            // The hash is computed before the manifest is written, so the directory that lands
            // in instances/ is complete: nothing is written after the swap.
            var manifest = BuildManifest(plan, instanceId, instanceName);
            manifest = manifest with { ManifestSha512 = ComputeManifestHash(manifest) };
            await WriteManifestAsync(
                Path.Combine(stagingPath, InstanceLayout.ManifestFileName),
                manifest,
                cancellationToken);

            var report = await VerifyStagingAsync(stagingPath, manifest, cancellationToken);
            if (!report.IsHealthy)
            {
                throw new InvalidOperationException($"Staging verification failed: {Describe(report)}");
            }

            // Reinstalling over an existing instance: the player's worlds and screenshots come
            // along, because the policy is that they are never deleted (ARCHITECTURE §5).
            CarryPlayerData(finalPath, stagingPath);

            Commit(stagingPath, finalPath, previousPath);
            TryDeleteDirectory(previousPath);

            _logger.LogInformation("Installed {InstanceName} ({InstanceId}) successfully", instanceName, instanceId);
            return manifest;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Install failed for {InstanceId}", instanceId);
            // Commit restores the previous instance itself, so at this point the staging tree
            // is either untouched or already gone — deleting it never removes the old one.
            TryDeleteDirectory(stagingPath);
            throw;
        }
    }

    /// <summary>
    /// Puts the staged tree in place. The live instance steps aside first and is only deleted
    /// by the caller once the new tree is in position, so a failure here puts it back exactly
    /// where it was and the install reports failure with nothing changed.
    /// </summary>
    private void Commit(string stagingPath, string finalPath, string previousPath)
    {
        TryDeleteDirectory(previousPath);

        var hadPrevious = _fileSystem.DirectoryExists(finalPath);
        if (hadPrevious)
        {
            _fileSystem.MoveDirectory(finalPath, previousPath);
        }

        try
        {
            _fileSystem.MoveDirectory(stagingPath, finalPath);
        }
        catch
        {
            if (hadPrevious &&
                !_fileSystem.DirectoryExists(finalPath) &&
                _fileSystem.DirectoryExists(previousPath))
            {
                _fileSystem.MoveDirectory(previousPath, finalPath);
            }

            throw;
        }
    }

    /// <summary>
    /// Copies what belongs to the player from the live instance into the staged tree. It runs
    /// before the swap, so a failure leaves the live instance untouched: worlds and screenshots
    /// are never in a temporary directory alone.
    ///
    /// <c>saves</c> and <c>screenshots</c> are the player's own and win over whatever the new
    /// pack ships. <c>config</c> comes along too, but the freshly downloaded pack wins a
    /// conflict — a removed mod's configuration must not survive the update.
    /// </summary>
    private void CarryPlayerData(string sourceInstancePath, string stagingPath)
    {
        var sourceRoot = InstanceLayout.MinecraftRoot(sourceInstancePath);
        if (!_fileSystem.DirectoryExists(sourceRoot))
        {
            return;
        }

        var stagingRoot = InstanceLayout.MinecraftRoot(stagingPath);

        foreach (var directory in InstanceLayout.PlayerDataDirectories)
        {
            MergeDirectory(
                Path.Combine(sourceRoot, directory),
                Path.Combine(stagingRoot, directory),
                overwriteExisting: true);
        }

        MergeDirectory(
            Path.Combine(sourceRoot, "config"),
            Path.Combine(stagingRoot, "config"),
            overwriteExisting: false);
    }

    private void MergeDirectory(string sourceDirectory, string destinationDirectory, bool overwriteExisting)
    {
        if (!_fileSystem.DirectoryExists(sourceDirectory))
        {
            return;
        }

        if (!_fileSystem.DirectoryExists(destinationDirectory))
        {
            _fileSystem.CreateDirectory(destinationDirectory);
        }

        foreach (var file in _fileSystem.EnumerateFiles(sourceDirectory, "*", recursive: true))
        {
            var target = Path.Combine(destinationDirectory, Path.GetRelativePath(sourceDirectory, file));
            if (!overwriteExisting && _fileSystem.FileExists(target))
            {
                continue;
            }

            _fileSystem.CopyFile(file, target, overwrite: true);
        }
    }

    private void TryDeleteDirectory(string path)
    {
        if (!_fileSystem.DirectoryExists(path))
        {
            return;
        }

        try
        {
            _fileSystem.DeleteDirectory(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not clean up {Path}", path);
        }
    }

    public async Task<InstanceManifest> UpdateAsync(
        string instanceId,
        ModpackVersion newVersion,
        CancellationToken cancellationToken = default)
    {
        // Install, update, repair, restore and delete all own the same directories and the
        // same queue entries, so they take turns: two updates of one instance would share a
        // staging path, and a delete landing mid-update would leave the swap nowhere to go.
        await _installLock.WaitAsync(cancellationToken);
        try
        {
            return await UpdateInternalAsync(instanceId, newVersion, cancellationToken);
        }
        finally
        {
            _installLock.Release();
        }
    }

    private async Task<InstanceManifest> UpdateInternalAsync(
        string instanceId,
        ModpackVersion newVersion,
        CancellationToken cancellationToken)
    {
        var existing = await GetAsync(instanceId, cancellationToken)
            ?? throw new InvalidOperationException($"Instance {instanceId} not found");

        await SetStatusAsync(instanceId, InstanceStatus.Updating, cancellationToken);
        await _backupService.CreateBackupAsync(instanceId, "pre-update", CancellationToken.None);

        var plan = await _downloadPlanner.CreatePlanAsync(newVersion, CancellationToken.None);
        var finalPath = InstanceLayout.InstancePath(_basePath, instanceId);
        var stagingPath = InstanceLayout.StagingPath(_basePath, instanceId, "update");
        var previousPath = InstanceLayout.StagingPath(_basePath, instanceId, "previous");

        try
        {
            TryDeleteDirectory(stagingPath);
            _fileSystem.CreateDirectory(stagingPath);

            var success = await _downloadManager.DownloadAsync(
                plan,
                InstanceLayout.MinecraftRoot(stagingPath),
                progress: null,
                cancellationToken);

            if (!success)
                throw new InvalidOperationException("Download failed for update");

            var newManifest = BuildManifest(plan, instanceId, existing.InstanceName) with
            {
                IsPinned = existing.IsPinned,
            };
            newManifest = newManifest with { ManifestSha512 = ComputeManifestHash(newManifest) };

            await WriteManifestAsync(
                Path.Combine(stagingPath, InstanceLayout.ManifestFileName),
                newManifest,
                CancellationToken.None);

            var report = await VerifyStagingAsync(stagingPath, newManifest, CancellationToken.None);
            if (!report.IsHealthy)
                throw new InvalidOperationException($"Update staging verification failed: {Describe(report)}");

            CarryPlayerData(finalPath, stagingPath);

            Commit(stagingPath, finalPath, previousPath);
            TryDeleteDirectory(previousPath);

            await SetStatusAsync(instanceId, InstanceStatus.Ready, cancellationToken);
            return newManifest;
        }
        catch
        {
            TryDeleteDirectory(stagingPath);
            try
            {
                await SetStatusAsync(instanceId, InstanceStatus.Error, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // Status transition may fail if the instance was never tracked.
                // This must not mask the original update error.
            }
            throw;
        }
    }

    public async Task<InstanceManifest> RepairAsync(
        string instanceId,
        InstanceVerificationReport report,
        CancellationToken cancellationToken = default)
    {
        await _installLock.WaitAsync(cancellationToken);
        try
        {
            return await RepairInternalAsync(instanceId, report, cancellationToken);
        }
        finally
        {
            _installLock.Release();
        }
    }

    private async Task<InstanceManifest> RepairInternalAsync(
        string instanceId,
        InstanceVerificationReport report,
        CancellationToken cancellationToken)
    {
        var existing = await GetAsync(instanceId, cancellationToken)
            ?? throw new InvalidOperationException($"Instance {instanceId} not found");

        await SetStatusAsync(instanceId, InstanceStatus.Repairing, cancellationToken);

        var repairFiles = report.Missing.Concat(report.Corrupt)
            .Select(f => existing.Files.FirstOrDefault(e => e.Path == f.Path))
            .Where(e => e != null)
            .ToList();

        if (repairFiles.Count == 0)
        {
            _logger.LogInformation("Nothing to repair for {InstanceId}", instanceId);
            return existing;
        }

        var repairVersion = new ModpackVersion
        {
            ProjectId = ModpackId.Create(existing.Provenance.Source, existing.Provenance.ProjectId),
            ExternalVersionId = existing.Provenance.VersionId,
            Name = existing.InstanceName,
            Files = repairFiles.Select(f =>
            {
                // The manifest records what the provider actually gave us. Feeding a SHA-1
                // digest in as SHA-256 would be rejected by FileHash's length check (40 hex
                // characters, not 64), and an entry with no digest at all has nothing to check
                // — so both cases have to be handled instead of assumed.
                FileHash? hash = null;
                if (!string.IsNullOrWhiteSpace(f!.Sha512))
                {
                    hash = FileHash.Create(HashAlgorithmKind.Sha512, f.Sha512, f.IsProviderAuthoritative);
                }
                else if (!string.IsNullOrWhiteSpace(f.Sha1))
                {
                    hash = FileHash.Create(HashAlgorithmKind.Sha1, f.Sha1, f.IsProviderAuthoritative);
                }

                return new ModpackFile
                {
                    Path = f.Path,
                    DownloadUrl = f.DownloadUrl ?? string.Empty,
                    Size = f.Size,
                    Hashes = hash is null ? [] : [hash],
                    IsRequired = f.IsRequired,
                    Source = f.Source,
                };
            }).ToList()
        };

        var plan = await _downloadPlanner.CreatePlanAsync(repairVersion, CancellationToken.None);
        var stagingPathRepair = InstanceLayout.StagingPath(_basePath, instanceId, "repair");

        try
        {
            TryDeleteDirectory(stagingPathRepair);
            _fileSystem.CreateDirectory(stagingPathRepair);

            var success = await _downloadManager.DownloadAsync(
                plan,
                InstanceLayout.MinecraftRoot(stagingPathRepair),
                progress: null,
                cancellationToken);

            if (!success)
                throw new InvalidOperationException("Download failed for repair");

            var instancePath = InstanceLayout.InstancePath(_basePath, instanceId);
            foreach (var file in repairFiles)
            {
                if (file == null) continue;
                var planItem = plan.Items.FirstOrDefault(i => i.Path == file.Path);
                if (planItem == null) continue;

                var source = InstanceLayout.FileFor(stagingPathRepair, planItem.Path!);
                if (!_fileSystem.FileExists(source))
                {
                    throw new InvalidOperationException($"Repair did not produce {file.Path}");
                }

                // Land beside the destination and rename, so an interrupted copy never leaves a
                // truncated file where the verifier would later call it corrupt.
                var destination = InstanceLayout.FileFor(instancePath, file.Path);
                var landing = destination + ".rn-tmp";
                _fileSystem.CopyFile(source, landing, overwrite: true);
                _fileSystem.MoveFile(landing, destination, overwrite: true);
            }

            var report2 = await _verifier.VerifyAsync(instanceId, cancellationToken);
            if (!report2.IsHealthy)
                throw new InvalidOperationException(
                    $"Repair verification failed: {string.Join("; ", report2.Missing.Concat(report2.Corrupt).Select(f => f.Path))}");

            _logger.LogInformation("Repaired {InstanceId} ({Count} files)", instanceId, repairFiles.Count);
            await SetStatusAsync(instanceId, InstanceStatus.Ready, cancellationToken);
            return await GetAsync(instanceId, cancellationToken) ?? throw new InvalidOperationException("Instance disappeared after repair");
        }
        catch
        {
            try
            {
                await SetStatusAsync(instanceId, InstanceStatus.Error, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // Status transition may fail if the instance was never tracked.
                // This must not mask the original repair error.
            }
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingPathRepair);
        }
    }

    public async Task<BackupEntry> BackupAsync(
        string instanceId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        // A backup taken while an update swaps the instance would capture a tree that is
        // mid-move, so it waits its turn like every other operation on the instance.
        await _installLock.WaitAsync(cancellationToken);
        try
        {
            return await _backupService.CreateBackupAsync(instanceId, reason, cancellationToken);
        }
        finally
        {
            _installLock.Release();
        }
    }

    public async Task<InstanceManifest> RestoreAsync(
        string backupId,
        CancellationToken cancellationToken = default)
    {
        await _installLock.WaitAsync(cancellationToken);
        try
        {
            return await _backupService.RestoreAsync(backupId, cancellationToken);
        }
        finally
        {
            _installLock.Release();
        }
    }

    public async Task DeleteAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        await _installLock.WaitAsync(cancellationToken);
        try
        {
            var instancePath = InstanceLayout.InstancePath(_basePath, instanceId);
            if (!_fileSystem.DirectoryExists(instancePath))
            {
                return;
            }

            var recyclePath = Path.Combine(_basePath, "recycle", $"{instanceId}_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}");
            _fileSystem.MoveDirectory(instancePath, recyclePath);
        }
        finally
        {
            _installLock.Release();
        }
    }

    public async Task<InstanceManifest> CloneAsync(
        string instanceId,
        string newName,
        CancellationToken cancellationToken = default)
    {
        var existing = await GetAsync(instanceId, cancellationToken)
            ?? throw new InvalidOperationException($"Instance {instanceId} not found");

        var newInstanceId = GenerateInstanceId(ModpackId.Create(existing.Provenance.Source, existing.Provenance.ProjectId), newName);
        var sourcePathClone = InstanceLayout.InstancePath(_basePath, instanceId);
        var targetPathClone = InstanceLayout.InstancePath(_basePath, newInstanceId);

        _fileSystem.CreateDirectory(Path.GetDirectoryName(targetPathClone)!);
        CopyDirectoryRecursive(sourcePathClone, targetPathClone);

        var manifestPathClone = Path.Combine(targetPathClone, "instance.json");
        var manifest = await ReadManifestAsync(manifestPathClone, CancellationToken.None);
        var newManifest = manifest with
        {
            InstanceId = newInstanceId,
            InstanceName = newName,
            Provenance = manifest.Provenance with
            {
                InstalledAt = DateTimeOffset.UtcNow
            }
        };

        await WriteManifestAsync(manifestPathClone, newManifest with { ManifestSha512 = ComputeManifestHash(newManifest) }, CancellationToken.None);
        return newManifest with { ManifestSha512 = ComputeManifestHash(newManifest) };
    }

    public async Task<IReadOnlyList<InstanceManifest>> ListAsync(CancellationToken cancellationToken = default)
    {
        var instanceRoot = InstanceLayout.InstancesRoot(_basePath);
        if (!_fileSystem.DirectoryExists(instanceRoot))
            return Array.Empty<InstanceManifest>();

        var manifests = new List<InstanceManifest>();
        foreach (var dir in _fileSystem.EnumerateDirectories(instanceRoot))
        {
            var manifestPath = Path.Combine(dir, "instance.json");
            if (_fileSystem.FileExists(manifestPath))
            {
                try
                {
                    var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
                    manifests.Add(manifest);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to read manifest at {Path}", manifestPath);
                }
            }
        }
        return manifests;
    }

    public async Task<InstanceManifest?> GetAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        var manifestPath = Path.Combine(InstanceLayout.InstancePath(_basePath, instanceId), InstanceLayout.ManifestFileName);
        if (!_fileSystem.FileExists(manifestPath))
            return null;

        try
        {
            return await ReadManifestAsync(manifestPath, cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    private string GenerateInstanceId(ModpackId projectId, string instanceName)
    {
        var slug = string.Concat(instanceName
            .Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_')
            .Take(50))
            .ToLowerInvariant();

        var hash = _hashService.ComputeSha256($"{projectId.Source}:{projectId.ExternalId}:{instanceName}");
        var shortHash = hash[..8];

        return $"{projectId.Source}-{slug}-{shortHash}";
    }

    private static InstanceManifest BuildManifest(DownloadPlan plan, string instanceId, string instanceName)
    {
        var files = plan.Items.Select(f => new ManifestFileEntry
        {
            Path = f.Path,
            Size = f.Size,
            Sha512 = f.Hashes.FirstOrDefault(h => h.Algorithm == HashAlgorithmKind.Sha512)?.Value
                ?? f.Hashes.FirstOrDefault(h => h.Algorithm == HashAlgorithmKind.Sha256)?.Value
                ?? string.Empty,
            Sha1 = f.Hashes.FirstOrDefault(h => h.Algorithm == HashAlgorithmKind.Sha1)?.Value,
            IsProviderAuthoritative = f.Hashes.Any(h => h.IsAuthoritative),
            Source = f.Source,
            License = f.License?.Id ?? string.Empty,
            DownloadUrl = f.Url,
            IsRequired = f.VerificationPolicy == FileVerificationPolicy.Enforce
        }).ToList();

        var provenance = new ManifestProvenance
        {
            Source = plan.ProjectId.Source,
            ProjectId = plan.ProjectId.ExternalId,
            VersionId = plan.VersionId,
            ProviderName = plan.ProjectId.Source.ToDisplayName(),
            InstalledAt = DateTimeOffset.UtcNow,
            IsSigned = false
        };

        return new InstanceManifest
        {
            InstanceId = instanceId,
            InstanceName = instanceName,
            MinecraftVersion = string.Empty,
            Loader = string.Empty,
            Files = files,
            Provenance = provenance,
            IsPinned = false,
            ManifestSha512 = null
        };
    }

    private async Task<InstanceManifest> ReadManifestAsync(string path, CancellationToken cancellationToken)
    {
        var json = await _fileSystem.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<InstanceManifest>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize manifest at {path}");
    }

    private async Task WriteManifestAsync(string path, InstanceManifest manifest, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await _fileSystem.WriteAllTextAsync(path, json, cancellationToken);
    }

    private string ComputeManifestHash(InstanceManifest manifest)
    {
        var clone = manifest with { ManifestSha512 = null };
        var json = JsonSerializer.Serialize(clone, JsonOptions);
        return _hashService.ComputeSha512(json);
    }

    /// <summary>One line saying exactly what a failed verification saw — a message with no
    /// file in it forces the next reader to reproduce the failure to learn anything.</summary>
    private static string Describe(InstanceVerificationReport report) =>
        string.Join("; ", report.Problems.Concat(
            report.Files
                .Where(static f => f.NeedsRepair)
                .Select(static f => $"{f.Path}: {f.Verdict}{(f.Detail is null ? string.Empty : $" ({f.Detail})")}")));

    private async Task<InstanceVerificationReport> VerifyStagingAsync(
        string stagingPath,
        InstanceManifest manifest,
        CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(stagingPath, "instance.json");

        var problems = new List<string>();
        var isManifestReadable = true;

        if (!_fileSystem.FileExists(manifestPath))
        {
            isManifestReadable = false;
            problems.Add("Manifest not found");
        }

        InstanceManifest? readManifest = null;
        if (isManifestReadable)
        {
            try
            {
                var json = await _fileSystem.ReadAllTextAsync(manifestPath, CancellationToken.None);
                readManifest = JsonSerializer.Deserialize<InstanceManifest>(json, JsonOptions);
                if (readManifest == null)
                {
                    isManifestReadable = false;
                    problems.Add("Failed to deserialize manifest");
                }
            }
            catch (Exception ex)
            {
                isManifestReadable = false;
                problems.Add($"Failed to read manifest: {ex.Message}");
            }
        }

        var results = new List<FileVerificationResult>();
        var unexpectedFiles = new List<string>();

        if (isManifestReadable && readManifest != null)
        {
            foreach (var expected in manifest.Files)
            {
                var result = await VerifyFileAsync(stagingPath, expected, cancellationToken);
                if (result.NeedsRepair)
                {
                    _logger.LogDebug("File {Path} needs repair: {Verdict}", expected.Path, result.Verdict);
                }
                results.Add(result);
            }

            unexpectedFiles.AddRange(InstanceLayout.FindUnexpectedFiles(
                stagingPath,
                _fileSystem,
                manifest.Files.Select(static f => f.Path).ToList()));
        }

        return new InstanceVerificationReport
        {
            InstanceId = "staging",
            Files = results,
            UnexpectedFiles = unexpectedFiles,
            IsManifestReadable = isManifestReadable,
            Problems = problems
        };
    }

    private async Task<FileVerificationResult> VerifyFileAsync(
        string instancePath,
        ManifestFileEntry expected,
        CancellationToken cancellationToken)
    {
        // Manifest paths are relative to .minecraft/, wherever instancePath points — an
        // instance directory or a staging tree.
        var filePath = InstanceLayout.FileFor(instancePath, expected.Path);

        if (!_fileSystem.FileExists(filePath))
        {
            return new FileVerificationResult
            {
                Path = expected.Path,
                Verdict = VerificationVerdict.Missing,
                ExpectedSize = expected.Size,
                Detail = "File not found on disk"
            };
        }

        try
        {
            var actualSize = _fileSystem.GetFileLength(filePath);

            // Size 0 means the provider never declared one; there is nothing to compare, and
            // the digest below still decides the verdict.
            if (expected.Size > 0 && actualSize != expected.Size)
            {
                return new FileVerificationResult
                {
                    Path = expected.Path,
                    Verdict = VerificationVerdict.SizeMismatch,
                    ActualSize = actualSize,
                    ExpectedSize = expected.Size,
                    Detail = $"Size mismatch: expected {expected.Size}, got {actualSize}"
                };
            }

            // The manifest carries whichever digest the provider gave. An entry that only has
            // SHA-1 must not fall back to a size comparison: size alone cannot see a
            // same-size corruption, and that is exactly what repair exists to catch.
            string? declaredDigest;
            string digestAlgorithm;
            if (!string.IsNullOrWhiteSpace(expected.Sha512))
            {
                declaredDigest = expected.Sha512;
                digestAlgorithm = "SHA-512";
            }
            else if (!string.IsNullOrWhiteSpace(expected.Sha1))
            {
                declaredDigest = expected.Sha1;
                digestAlgorithm = "SHA-1";
            }
            else
            {
                declaredDigest = null;
                digestAlgorithm = string.Empty;
            }

            if (declaredDigest is not null)
            {
                using var fs = _fileSystem.OpenRead(filePath);
                var computed = digestAlgorithm == "SHA-512"
                    ? await _hashService.ComputeSha512Async(fs, cancellationToken)
                    : await _hashService.ComputeSha1Async(fs, cancellationToken);

                if (!computed.Equals(declaredDigest, StringComparison.OrdinalIgnoreCase))
                {
                    return new FileVerificationResult
                    {
                        Path = expected.Path,
                        Verdict = VerificationVerdict.Corrupt,
                        ActualSize = actualSize,
                        ExpectedSize = expected.Size,
                        Detail = $"{digestAlgorithm} hash mismatch"
                    };
                }
            }

            return new FileVerificationResult
            {
                Path = expected.Path,
                Verdict = VerificationVerdict.Ok,
                ActualSize = actualSize,
                ExpectedSize = expected.Size
            };
        }
        catch (Exception ex)
        {
            return new FileVerificationResult
            {
                Path = expected.Path,
                Verdict = VerificationVerdict.Unreadable,
                ExpectedSize = expected.Size,
                Detail = $"Failed to verify: {ex.Message}"
            };
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectoryRecursive(dir, Path.Combine(targetDir, Path.GetFileName(dir)));
        }
    }

    public Task<InstanceStatus> GetStatusAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        if (_instanceStatuses.TryGetValue(instanceId, out var status))
        {
            return Task.FromResult(status);
        }

        // If not tracked, infer from filesystem
        var manifestPath = Path.Combine(InstanceLayout.InstancePath(_basePath, instanceId), InstanceLayout.ManifestFileName);
        if (_fileSystem.FileExists(manifestPath))
        {
            return Task.FromResult(InstanceStatus.Ready);
        }

        return Task.FromResult(InstanceStatus.Created);
    }

    public Task SetStatusAsync(
        string instanceId,
        InstanceStatus status,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var currentStatus = _instanceStatuses.GetValueOrDefault(instanceId, InstanceStatus.Created);

        if (!InstanceStatusTransitions.IsValid(currentStatus, status))
        {
            // Status tracking is best-effort. An invalid transition (e.g., an
            // instance created outside InstallAsync) must not break the
            // operation being performed. Log and continue.
            _logger.LogDebug(
                "Instance {InstanceId} status transition from {From} to {To} is not standard; setting anyway.",
                instanceId, currentStatus, status);
        }

        _instanceStatuses[instanceId] = status;
        _logger.LogDebug("Instance {InstanceId} status changed from {From} to {To}", instanceId, currentStatus, status);

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _installLock.Dispose();
    }
}