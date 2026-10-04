using System;
using RedeNerd.Application.Abstractions;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Installations;
using RedeNerd.Domain.Installations;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

public sealed class BackupService : IBackupService
{
    private readonly IFileSystem _fileSystem;
    private readonly IHashService _hashService;
    private readonly ILogger<BackupService> _logger;

    public BackupService(
        IFileSystem fileSystem,
        IHashService hashService,
        ILogger<BackupService> logger)
    {
        _fileSystem = fileSystem;
        _hashService = hashService;
        _logger = logger;
    }

    public async Task<BackupEntry> CreateBackupAsync(
        string instanceId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var instancePath = InstanceLayout.InstancePath(_fileSystem.BasePath, instanceId);
        var backupId = Guid.NewGuid().ToString("N");
        var timestamp = DateTimeOffset.UtcNow;
        var backupPath = Path.Combine(_fileSystem.BasePath, "backups", instanceId, $"{timestamp:yyyyMMdd_HHmmss}_{backupId[..8]}");

        _fileSystem.CreateDirectory(backupPath);

        try
        {
            var manifestSrc = Path.Combine(InstanceLayout.InstancePath(_fileSystem.BasePath, instanceId), InstanceLayout.ManifestFileName);
            var manifestDest = Path.Combine(backupPath, "instance.json");
            if (_fileSystem.FileExists(manifestSrc))
            {
                _fileSystem.CopyFile(manifestSrc, manifestDest, overwrite: true);
            }

            var savesSrc = Path.Combine(InstanceLayout.MinecraftRoot(_fileSystem.BasePath, instanceId), "saves");
            var savesDest = Path.Combine(backupPath, "saves");
            if (_fileSystem.DirectoryExists(savesSrc))
            {
                CopyDirectoryRecursive(savesSrc, savesDest);
            }

            var configSrc = Path.Combine(InstanceLayout.MinecraftRoot(_fileSystem.BasePath, instanceId), "config");
            var configDest = Path.Combine(backupPath, "config");
            if (_fileSystem.DirectoryExists(configSrc))
            {
                CopyDirectoryRecursive(configSrc, configDest);
            }

            var backupManifest = new BackupManifest
            {
                Id = backupId,
                InstanceId = instanceId,
                CreatedAt = DateTimeOffset.UtcNow,
                Reason = reason,
                FileCount = CountFiles(backupPath),
                SizeBytes = CalculateSize(backupPath),
                IsValid = true
            };

            var manifestPath = Path.Combine(backupPath, "backup.json");
            await _fileSystem.WriteAllTextAsync(
                manifestPath,
                JsonSerializer.Serialize(backupManifest, JsonOptions),
                CancellationToken.None);

            var entry = new BackupEntry
            {
                Id = backupId,
                InstanceId = instanceId,
                CreatedAt = DateTimeOffset.UtcNow,
                Reason = reason,
                SizeBytes = CalculateSize(backupPath),
                FileCount = CountFiles(backupPath),
                IsValid = true
            };

            _logger.LogInformation("Created backup {BackupId} for instance {InstanceId} ({Size} bytes, {Count} files)",
                backupId, instanceId, entry.SizeBytes, entry.FileCount);

            return entry;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create backup for instance {InstanceId}", instanceId);
            var backupDir = Path.Combine(_fileSystem.BasePath, "backups", instanceId);
            if (_fileSystem.DirectoryExists(backupDir))
            {
                try { _fileSystem.DeleteDirectory(backupDir, recursive: true); } catch { }
            }
            throw;
        }
    }

    public async Task<InstanceManifest> RestoreAsync(
        string backupId,
        CancellationToken cancellationToken = default)
    {
        var backupDir = FindBackupDirectory(backupId);
        if (backupDir == null)
            throw new InvalidOperationException($"Backup {backupId} not found");

        var instanceId = FindInstanceId(backupId);
        if (instanceId == null)
            throw new InvalidOperationException($"Cannot determine instance for backup {backupId}");

        var instancePath = InstanceLayout.InstancePath(_fileSystem.BasePath, instanceId);
        var backupPath = backupDir;

        var manifestPath = Path.Combine(backupPath, "backup.json");
        if (!_fileSystem.FileExists(manifestPath))
            throw new InvalidOperationException($"Backup manifest not found for {backupId}");

        var manifestJson = await _fileSystem.ReadAllTextAsync(manifestPath, CancellationToken.None);
        var backupManifest = JsonSerializer.Deserialize<BackupManifest>(manifestJson, JsonOptions);

        var tempBackup = Path.Combine(_fileSystem.BasePath, "backups", "temp_restore", Guid.NewGuid().ToString("N"));
        if (_fileSystem.DirectoryExists(instancePath))
        {
            _fileSystem.MoveDirectory(instancePath, tempBackup);
        }

        try
        {
            CopyDirectoryRecursive(Path.Combine(backupPath, "saves"), Path.Combine(instancePath, ".minecraft", "saves"));
            CopyDirectoryRecursive(Path.Combine(backupPath, "config"), Path.Combine(instancePath, ".minecraft", "config"));
            _fileSystem.CopyFile(Path.Combine(backupPath, "instance.json"), Path.Combine(instancePath, "instance.json"), overwrite: true);

            _logger.LogInformation("Restored instance from backup {BackupId}", backupId);

            var restoredManifestPath = Path.Combine(instancePath, "instance.json");
            var json = await _fileSystem.ReadAllTextAsync(restoredManifestPath, CancellationToken.None);
            return JsonSerializer.Deserialize<InstanceManifest>(json, JsonOptions)!;
        }
        catch
        {
            if (_fileSystem.DirectoryExists(instancePath))
                _fileSystem.DeleteDirectory(instancePath, recursive: true);
            _fileSystem.MoveDirectory(tempBackup, instancePath);
            throw;
        }
        finally
        {
            if (_fileSystem.DirectoryExists(tempBackup))
                _fileSystem.DeleteDirectory(tempBackup, recursive: true);
        }
    }

    public async Task<IReadOnlyList<BackupEntry>> ListBackupsAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        var backupsDir = Path.Combine(_fileSystem.BasePath, "backups", instanceId);
        if (!_fileSystem.DirectoryExists(backupsDir))
            return Array.Empty<BackupEntry>();

        var entries = new List<BackupEntry>();
        foreach (var dir in _fileSystem.EnumerateDirectories(backupsDir))
        {
            var manifestPath = Path.Combine(dir, "backup.json");
            if (_fileSystem.FileExists(manifestPath))
            {
                try
                {
                    var json = await _fileSystem.ReadAllTextAsync(manifestPath, cancellationToken);
                    var manifest = JsonSerializer.Deserialize<BackupManifest>(json, JsonOptions);
                    if (manifest != null)
                    {
                        entries.Add(new BackupEntry
                        {
                            Id = manifest.Id,
                            InstanceId = manifest.InstanceId,
                            CreatedAt = manifest.CreatedAt,
                            Reason = manifest.Reason,
                            SizeBytes = manifest.SizeBytes,
                            FileCount = manifest.FileCount,
                            IsValid = manifest.IsValid
                        });
                    }
                }
                catch { /* skip invalid */ }
            }
        }
        return entries.OrderByDescending(e => e.CreatedAt).ToList();
    }

    public async Task DeleteBackupAsync(string backupId, CancellationToken cancellationToken = default)
    {
        var backupDir = FindBackupDirectory(backupId);
        if (backupDir != null && _fileSystem.DirectoryExists(backupDir))
        {
            _fileSystem.DeleteDirectory(backupDir, recursive: true);
        }
    }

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

    private static int CountFiles(string directory)
    {
        if (!Directory.Exists(directory)) return 0;
        return Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length;
    }

    private static long CalculateSize(string directory)
    {
        if (!Directory.Exists(directory)) return 0;
        return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);
    }

    private string? FindBackupDirectory(string backupId)
    {
        var backupsRoot = Path.Combine(_fileSystem.BasePath, "backups");
        if (!Directory.Exists(backupsRoot)) return null;

        foreach (var instanceDir in Directory.GetDirectories(backupsRoot))
        {
            foreach (var backupDir in Directory.GetDirectories(instanceDir))
            {
                var manifestPath = Path.Combine(backupDir, "backup.json");
                if (File.Exists(manifestPath))
                {
                    try
                    {
                        var json = File.ReadAllText(manifestPath);
                        var manifest = JsonSerializer.Deserialize<BackupManifest>(json, JsonOptions);
                        if (manifest?.Id == backupId)
                            return backupDir;
                    }
                    catch { }
                }
            }
        }
        return null;
    }

    private string? FindInstanceId(string backupId)
    {
        var dir = FindBackupDirectory(backupId);
        if (dir == null) return null;
        return Path.GetFileName(Path.GetDirectoryName(dir));
    }

    private sealed record BackupManifest
    {
        public required string Id { get; init; }
        public required string InstanceId { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public string? Reason { get; init; }
        public int FileCount { get; init; }
        public long SizeBytes { get; init; }
        public bool IsValid { get; init; } = true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
}