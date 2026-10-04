using RedeNerd.Application.Abstractions;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// Manages mods within an instance: list, install, remove, enable, disable.
/// </summary>
/// <remarks>
/// Installation fetches files through the Download Engine — the same queue, retries,
/// digest verification and cache every other download goes through. This service does
/// not know about CurseForge or Modrinth; those are provider concerns.
///
/// A mod is either <c>mods/x.jar</c> (enabled) or <c>mods/x.jar.disabled</c> (disabled,
/// the convention Minecraft itself uses). The id of a mod is the file name without its
/// jar extension and without the disabled suffix, so list, remove, enable and disable
/// all address the same file.
/// </remarks>
public sealed class ModManager : IModManager
{
    private const string DisabledSuffix = ".disabled";

    private readonly IFileSystem _fileSystem;
    private readonly IHashService _hashService;
    private readonly IDownloadManager _downloadManager;
    private readonly string _basePath;

    public ModManager(
        IFileSystem fileSystem,
        IHashService hashService,
        IDownloadManager downloadManager)
    {
        _fileSystem = fileSystem;
        _hashService = hashService;
        _downloadManager = downloadManager;
        _basePath = fileSystem.BasePath;
    }

    public async Task<IReadOnlyList<ModInfo>> ListModsAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var modsDir = Path.Combine(InstanceLayout.MinecraftRoot(_basePath, instanceId), "mods");
        if (!_fileSystem.DirectoryExists(modsDir))
        {
            return [];
        }

        var mods = new List<ModInfo>();
        foreach (var file in _fileSystem.EnumerateFiles(modsDir, "*", recursive: false))
        {
            var fileName = Path.GetFileName(file);
            if (!IsModFile(fileName))
            {
                continue;
            }

            long fileSize;
            string? sha512 = null;
            try
            {
                fileSize = _fileSystem.GetFileLength(file);
                await using var stream = _fileSystem.OpenRead(file);
                sha512 = await _hashService.ComputeSha512Async(stream, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file that cannot be read is still listed: hiding it would tell the
                // player the mod is gone when it is only unreadable right now.
                fileSize = 0;
            }

            var modId = ModIdOf(fileName);
            mods.Add(new ModInfo
            {
                Id = modId,
                Name = modId,
                FilePath = $"mods/{fileName}",
                IsEnabled = IsEnabledFileName(fileName),
                FileSize = fileSize,
                Sha512 = sha512,
            });
        }

        return mods;
    }

    public async Task<ModInfo> InstallModAsync(
        string instanceId,
        ModInfo modInfo,
        string downloadUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(modInfo);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadUrl);

        var instancePath = InstanceLayout.InstancePath(_basePath, instanceId);
        if (!_fileSystem.DirectoryExists(instancePath))
        {
            throw new InvalidOperationException($"Instance {instanceId} not found");
        }

        var fileName = ModFileName(modInfo);
        var minecraftRoot = InstanceLayout.MinecraftRoot(instancePath);
        var modsDir = Path.Combine(minecraftRoot, "mods");
        _fileSystem.CreateDirectory(modsDir);

        // Installing over a disabled copy would leave the same mod on disk twice, and
        // Minecraft would load the jar while the .disabled file lingered.
        var disabledPath = Path.Combine(modsDir, fileName + DisabledSuffix);
        if (_fileSystem.FileExists(disabledPath))
        {
            _fileSystem.DeleteFile(disabledPath);
        }

        IReadOnlyList<FileHash> hashes = string.IsNullOrWhiteSpace(modInfo.Sha512)
            ? []
            : [FileHash.Create(HashAlgorithmKind.Sha512, modInfo.Sha512, isAuthoritative: true)];

        var plan = new DownloadPlan
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, $"mod/{modInfo.Id}"),
            VersionId = string.IsNullOrWhiteSpace(modInfo.Version) ? "latest" : modInfo.Version,
            Items =
            [
                new DownloadItem
                {
                    Path = $"mods/{fileName}",
                    Url = downloadUrl,
                    Size = modInfo.FileSize,
                    Hashes = hashes,
                },
            ],
        };

        var ok = await _downloadManager.DownloadAsync(plan, minecraftRoot, progress: null, cancellationToken);
        if (!ok)
        {
            throw new InvalidOperationException($"Download of mod '{modInfo.Id}' failed");
        }

        var installedPath = Path.Combine(modsDir, fileName);
        if (!_fileSystem.FileExists(installedPath))
        {
            throw new InvalidOperationException($"Download of mod '{modInfo.Id}' reported success but produced no file");
        }

        long fileSize;
        string? sha512;
        try
        {
            fileSize = _fileSystem.GetFileLength(installedPath);
            await using var stream = _fileSystem.OpenRead(installedPath);
            sha512 = await _hashService.ComputeSha512Async(stream, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Installed mod '{modInfo.Id}' could not be read back", ex);
        }

        return modInfo with
        {
            FilePath = $"mods/{fileName}",
            IsEnabled = true,
            FileSize = fileSize,
            Sha512 = sha512,
        };
    }

    public Task<bool> RemoveModAsync(
        string instanceId,
        string modId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);

        var modsDir = Path.Combine(InstanceLayout.MinecraftRoot(_basePath, instanceId), "mods");
        if (!_fileSystem.DirectoryExists(modsDir))
        {
            return Task.FromResult(false);
        }

        // Enabled and disabled copies are both removable: a disabled mod is still installed.
        foreach (var file in _fileSystem.EnumerateFiles(modsDir, "*", recursive: false))
        {
            var fileName = Path.GetFileName(file);
            if (!IsModFile(fileName))
            {
                continue;
            }

            if (string.Equals(ModIdOf(fileName), modId, StringComparison.OrdinalIgnoreCase))
            {
                _fileSystem.DeleteFile(file);
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }

    public Task<ModInfo> EnableModAsync(
        string instanceId,
        string modId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);

        var modsDir = Path.Combine(InstanceLayout.MinecraftRoot(_basePath, instanceId), "mods");
        if (!_fileSystem.DirectoryExists(modsDir))
        {
            throw new InvalidOperationException($"Mods directory not found for instance {instanceId}");
        }

        foreach (var file in _fileSystem.EnumerateFiles(modsDir, "*", recursive: false))
        {
            var fileName = Path.GetFileName(file);
            if (IsEnabledFileName(fileName))
            {
                continue;
            }

            if (!string.Equals(ModIdOf(fileName), modId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var newFileName = fileName[..^DisabledSuffix.Length];
            var newPath = Path.Combine(modsDir, newFileName);
            _fileSystem.MoveFile(file, newPath, overwrite: true);

            return Task.FromResult(new ModInfo
            {
                Id = modId,
                Name = modId,
                FilePath = $"mods/{newFileName}",
                IsEnabled = true,
            });
        }

        throw new InvalidOperationException($"Mod '{modId}' not found in instance {instanceId}");
    }

    public Task<ModInfo> DisableModAsync(
        string instanceId,
        string modId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);

        var modsDir = Path.Combine(InstanceLayout.MinecraftRoot(_basePath, instanceId), "mods");
        if (!_fileSystem.DirectoryExists(modsDir))
        {
            throw new InvalidOperationException($"Mods directory not found for instance {instanceId}");
        }

        foreach (var file in _fileSystem.EnumerateFiles(modsDir, "*", recursive: false))
        {
            var fileName = Path.GetFileName(file);
            if (!IsModFile(fileName) || !IsEnabledFileName(fileName))
            {
                continue;
            }

            if (!string.Equals(ModIdOf(fileName), modId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var newFileName = fileName + DisabledSuffix;
            var newPath = Path.Combine(modsDir, newFileName);
            _fileSystem.MoveFile(file, newPath, overwrite: true);

            return Task.FromResult(new ModInfo
            {
                Id = modId,
                Name = modId,
                FilePath = $"mods/{newFileName}",
                IsEnabled = false,
            });
        }

        throw new InvalidOperationException($"Mod '{modId}' not found in instance {instanceId}");
    }

    /// <summary>The file an install writes: the declared path when it names a jar,
    /// otherwise the mod id. Disabled installs still land as an enabled jar.</summary>
    private static string ModFileName(ModInfo modInfo)
    {
        var declared = Path.GetFileName(modInfo.FilePath);
        if (!string.IsNullOrWhiteSpace(declared))
        {
            var trimmed = declared.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
                ? declared[..^DisabledSuffix.Length]
                : declared;

            if (trimmed.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        var id = modInfo.Id.Trim('.').Replace('/', '-').Replace('\\', '-');
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("O mod precisa de um FilePath terminado em .jar ou de um Id utilizável.", nameof(modInfo));
        }

        return $"{id}.jar";
    }

    private static bool IsModFile(string fileName) =>
        IsEnabledFileName(fileName) ||
        fileName.EndsWith($"jar{DisabledSuffix}", StringComparison.OrdinalIgnoreCase);

    private static bool IsEnabledFileName(string fileName) =>
        fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);

    /// <summary>The identity every operation addresses: file name, jar extension and
    /// disabled suffix removed, so <c>sodium.jar</c> and <c>sodium.jar.disabled</c> are
    /// the same mod.</summary>
    private static string ModIdOf(string fileName)
    {
        var name = fileName.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^DisabledSuffix.Length]
            : fileName;

        return Path.GetFileNameWithoutExtension(name);
    }
}
