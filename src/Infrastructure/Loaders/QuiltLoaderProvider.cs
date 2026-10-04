using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.InstanceManagerImpl;

namespace RedeNerd.Infrastructure.Loaders;

/// <summary>
/// Quilt loader provider that fetches loader versions from Quilt meta API
/// and installs them using the download engine.
/// </summary>
public sealed class QuiltLoaderProvider : IModLoaderProvider
{
    private readonly HttpClient _httpClient;
    private readonly IFileSystem _fileSystem;
    private readonly IDownloadManager _downloadManager;
    private readonly ILogger<QuiltLoaderProvider> _logger;

    public QuiltLoaderProvider(
        HttpClient httpClient,
        IFileSystem fileSystem,
        IDownloadManager downloadManager,
        ILogger<QuiltLoaderProvider> logger)
    {
        _httpClient = httpClient;
        _fileSystem = fileSystem;
        _downloadManager = downloadManager;
        _logger = logger;
    }

    public string LoaderId => "quilt";

    public bool CanHandle(string loaderId) =>
        string.Equals(loaderId, "quilt", StringComparison.OrdinalIgnoreCase);

    public async Task<bool> PrepareLoaderAsync(
        string instanceId,
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loaderVersion);

        try
        {
            var loaderInfo = await GetLoaderInfoAsync(minecraftVersion, loaderVersion, cancellationToken);
            if (loaderInfo is null)
            {
                _logger.LogWarning("Quilt loader {Version} not found for Minecraft {McVersion}", loaderVersion, minecraftVersion);
                return false;
            }

            var installDir = Path.Combine(_fileSystem.BasePath, InstanceLayout.InstancesDirectoryName, instanceId);
            var minecraftRoot = Path.Combine(installDir, InstanceLayout.MinecraftDirectoryName);
            var librariesDir = Path.Combine(minecraftRoot, "libraries");

            _fileSystem.CreateDirectory(librariesDir);

            // Download the Quilt installer JAR
            var plan = CreateDownloadPlan(loaderInfo);
            var ok = await _downloadManager.DownloadAsync(plan, minecraftRoot, progress: null, cancellationToken);
            if (!ok)
            {
                _logger.LogError("Failed to download Quilt installer {Version} for Minecraft {McVersion}", loaderVersion, minecraftVersion);
                return false;
            }

            // Run the Quilt installer
            var installerPath = FindFileRecursive(librariesDir, $"quilt-installer-{loaderVersion}.jar")!;
            if (!_fileSystem.FileExists(installerPath))
            {
                _logger.LogError("Quilt installer not found at expected path after download");
                return false;
            }

            var success = await RunQuiltInstallerAsync(installerPath, minecraftRoot, minecraftVersion, loaderVersion, cancellationToken);
            if (!success)
            {
                _logger.LogError("Quilt installer execution failed");
                return false;
            }

            _logger.LogInformation("Quilt loader {Version} installed successfully for Minecraft {McVersion} in instance {InstanceId}",
                loaderVersion, minecraftVersion, instanceId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to prepare Quilt loader {Version} for Minecraft {McVersion}", loaderVersion, minecraftVersion);
            return false;
        }
    }

    public async Task<string?> GetRecommendedVersionAsync(
        string minecraftVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);

        try
        {
            var versions = await GetAvailableLoaderVersionsAsync(minecraftVersion, cancellationToken);
            if (versions.Count == 0)
                return null;

            // Return the latest stable version (first in the list)
            return versions[0].Loader.Version;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get recommended Quilt version for Minecraft {McVersion}", minecraftVersion);
            return null;
        }
    }

    private async Task<QuiltVersionResponse?> GetLoaderInfoAsync(
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken)
    {
        var versions = await GetAvailableLoaderVersionsAsync(minecraftVersion, cancellationToken);
        return versions.FirstOrDefault(v =>
            string.Equals(v.Loader.Version, loaderVersion, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<List<QuiltVersionResponse>> GetAvailableLoaderVersionsAsync(
        string minecraftVersion,
        CancellationToken cancellationToken)
    {
        var url = $"https://meta.quiltmc.org/v3/versions/loader/{minecraftVersion}";
        var response = await _httpClient.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Failed to fetch Quilt loader versions for Minecraft {McVersion}: {StatusCode}", minecraftVersion, response.StatusCode);
            return [];
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        var versions = JsonSerializer.Deserialize<List<QuiltVersionResponse>>(content, JsonOptions.Default);
        return versions ?? [];
    }

    private static DownloadPlan CreateDownloadPlan(QuiltVersionResponse info)
    {
        var installer = info.Loader;
        var item = new DownloadItem
        {
            Path = $"libraries/org/quiltmc/quilt-installer/{installer.Version}/quilt-installer-{installer.Version}.jar",
            Url = installer.Url,
            Size = installer.Size,
            Hashes = installer.Sha256 != null ? [FileHash.Create(HashAlgorithmKind.Sha256, installer.Sha256, isAuthoritative: true)] : [],
        };

        return new DownloadPlan
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, $"quilt-installer-{installer.Version}", "quilt"),
            VersionId = installer.Version,
            Items = [item],
        };
    }

    private async Task<bool> RunQuiltInstallerAsync(
        string installerPath,
        string minecraftRoot,
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "-jar", installerPath,
            "install",
            "client",
            minecraftVersion,
            loaderVersion,
            "--install-dir", minecraftRoot,
            "--no-profile"
        };

        _logger.LogInformation("Running Quilt installer: java {Args}", string.Join(" ", arguments));

        var javaExe = FindJavaExecutable();
        if (string.IsNullOrWhiteSpace(javaExe))
        {
            _logger.LogError("No Java executable found to run Quilt installer");
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = javaExe,
            Arguments = string.Join(" ", arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)),
            WorkingDirectory = minecraftRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi);
        if (process == null)
        {
            _logger.LogError("Failed to start Quilt installer process");
            return false;
        }

        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            _logger.LogError("Quilt installer exited with code {ExitCode}. Stdout: {Stdout}. Stderr: {Stderr}",
                process.ExitCode, stdout, stderr);
            return false;
        }

        _logger.LogInformation("Quilt installer completed successfully");
        return true;
    }

    private string? FindJavaExecutable()
    {
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(javaHome))
        {
            var javaExe = Path.Combine(javaHome, "bin", "java");
            if (_fileSystem.FileExists(javaExe))
                return javaExe;
        }

        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        foreach (var dir in pathDirs)
        {
            var javaExe = Path.Combine(dir, "java");
            if (_fileSystem.FileExists(javaExe))
                return javaExe;
        }

        return null;
    }

    private string? FindFileRecursive(string rootDir, string fileName)
    {
        try
        {
            foreach (var file in _fileSystem.EnumerateFiles(rootDir, fileName, recursive: true))
            {
                return file;
            }
        }
        catch
        {
            // Ignore
        }
        return null;
    }

    private static class JsonOptions
    {
        public static readonly JsonSerializerOptions Default = new()
        {
            PropertyNameCaseInsensitive = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
    }
}

/// <summary>
/// Quilt meta API response types.
/// </summary>
internal sealed class QuiltVersionResponse
{
    [JsonPropertyName("loader")]
    public required QuiltLoader Loader { get; set; }

    [JsonPropertyName("intermediary")]
    public required QuiltIntermediary Intermediary { get; set; }
}

internal sealed class QuiltLoader
{
    [JsonPropertyName("version")]
    public required string Version { get; set; }

    [JsonPropertyName("stable")]
    public required bool Stable { get; set; }

    [JsonPropertyName("url")]
    public required string Url { get; set; }

    [JsonPropertyName("size")]
    public required long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}

internal sealed class QuiltIntermediary
{
    [JsonPropertyName("version")]
    public required string Version { get; set; }
}

internal sealed class QuiltLoaderInfo
{
    public required QuiltLoader Loader { get; init; }
}