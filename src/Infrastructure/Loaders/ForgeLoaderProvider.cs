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
/// Forge loader provider that fetches loader versions from Forge Maven metadata
/// and installs them using the download engine.
/// </summary>
public sealed class ForgeLoaderProvider : IModLoaderProvider
{
    private readonly HttpClient _httpClient;
    private readonly IFileSystem _fileSystem;
    private readonly IDownloadManager _downloadManager;
    private readonly ILogger<ForgeLoaderProvider> _logger;

    public ForgeLoaderProvider(
        HttpClient httpClient,
        IFileSystem fileSystem,
        IDownloadManager downloadManager,
        ILogger<ForgeLoaderProvider> logger)
    {
        _httpClient = httpClient;
        _fileSystem = fileSystem;
        _downloadManager = downloadManager;
        _logger = logger;
    }

    public string LoaderId => "forge";

    public bool CanHandle(string loaderId) =>
        string.Equals(loaderId, "forge", StringComparison.OrdinalIgnoreCase);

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
            var versionInfo = await GetVersionInfoAsync(minecraftVersion, loaderVersion, cancellationToken);
            if (versionInfo is null)
            {
                _logger.LogWarning("Forge loader {Version} not found for Minecraft {McVersion}", loaderVersion, minecraftVersion);
                return false;
            }

            var installDir = Path.Combine(_fileSystem.BasePath, InstanceLayout.InstancesDirectoryName, instanceId);
            var minecraftRoot = Path.Combine(installDir, InstanceLayout.MinecraftDirectoryName);
            var librariesDir = Path.Combine(minecraftRoot, "libraries");

            _fileSystem.CreateDirectory(librariesDir);

            // Download the Forge installer JAR
            var plan = CreateDownloadPlan(versionInfo);
            var ok = await _downloadManager.DownloadAsync(plan, minecraftRoot, progress: null, cancellationToken);
            if (!ok)
            {
                _logger.LogError("Failed to download Forge installer {Version} for Minecraft {McVersion}", loaderVersion, minecraftVersion);
                return false;
            }

            // Run the Forge installer
            var installerPath = FindFileRecursive(librariesDir, $"forge-{minecraftVersion}-{loaderVersion}-installer.jar")!;
            if (!_fileSystem.FileExists(installerPath))
            {
                installerPath = FindFileRecursive(librariesDir, "forge-*-installer.jar")!;
            }

            if (!_fileSystem.FileExists(installerPath))
            {
                _logger.LogError("Forge installer not found at expected path after download");
                return false;
            }

            var success = await RunForgeInstallerAsync(installerPath, minecraftRoot, minecraftVersion, loaderVersion, cancellationToken);
            if (!success)
            {
                _logger.LogError("Forge installer execution failed");
                return false;
            }

            _logger.LogInformation("Forge loader {Version} installed successfully for Minecraft {McVersion} in instance {InstanceId}",
                loaderVersion, minecraftVersion, instanceId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to prepare Forge loader {Version} for Minecraft {McVersion}", loaderVersion, minecraftVersion);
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
            var versions = await GetAvailableVersionsAsync(minecraftVersion, cancellationToken);
            if (versions.Count == 0)
                return null;

            // Return the latest recommended version (first in the list, they're sorted newest first)
            return versions[0];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get recommended Forge version for Minecraft {McVersion}", minecraftVersion);
            return null;
        }
    }

    private async Task<ForgeVersionInfo?> GetVersionInfoAsync(
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken)
    {
        var versions = await GetAvailableVersionsAsync(minecraftVersion, cancellationToken);
        var matchingVersion = versions.FirstOrDefault(v =>
            string.Equals(v, loaderVersion, StringComparison.OrdinalIgnoreCase));

        if (matchingVersion == null)
            return null;

        return new ForgeVersionInfo
        {
            MinecraftVersion = minecraftVersion,
            LoaderVersion = matchingVersion,
        };
    }

    private async Task<List<string>> GetAvailableVersionsAsync(
        string minecraftVersion,
        CancellationToken cancellationToken)
    {
        // Forge uses maven metadata to list available versions
        var url = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
        var response = await _httpClient.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Failed to fetch Forge versions: {StatusCode}", response.StatusCode);
            return [];
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        var versions = ParseMavenMetadata(content, minecraftVersion);
        return versions;
    }

    private static List<string> ParseMavenMetadata(string xml, string minecraftVersion)
    {
        var versions = new List<string>();
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var ns = doc.Root?.GetDefaultNamespace() ?? System.Xml.Linq.XNamespace.None;

            foreach (var version in doc.Descendants(ns + "version"))
            {
                var ver = version.Value.Trim();
                // Filter for the specific Minecraft version
                // Forge versions are in format: minecraftVersion-loaderVersion (e.g., "1.20.1-47.2.0")
                if (ver.StartsWith(minecraftVersion + "-", StringComparison.OrdinalIgnoreCase))
                {
                    var loaderVer = ver[(minecraftVersion.Length + 1)..];
                    if (!versions.Contains(loaderVer))
                        versions.Add(loaderVer);
                }
            }

            // Sort descending (newest first)
            versions.Sort((a, b) => string.Compare(b, a, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            // Ignore parsing errors
        }

        return versions;
    }

    private static DownloadPlan CreateDownloadPlan(ForgeVersionInfo info)
    {
        var installerUrl = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{info.MinecraftVersion}-{info.LoaderVersion}/forge-{info.MinecraftVersion}-{info.LoaderVersion}-installer.jar";

        var item = new DownloadItem
        {
            Path = $"libraries/net/minecraftforge/forge/{info.MinecraftVersion}-{info.LoaderVersion}/forge-{info.MinecraftVersion}-{info.LoaderVersion}-installer.jar",
            Url = installerUrl,
            Size = 0, // Unknown size
        };

        return new DownloadPlan
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, $"forge-{info.MinecraftVersion}-{info.LoaderVersion}", "forge"),
            VersionId = info.LoaderVersion,
            Items = [item],
        };
    }

    private async Task<bool> RunForgeInstallerAsync(
        string installerPath,
        string minecraftRoot,
        string minecraftVersion,
        string loaderVersion,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "-jar", installerPath,
            "--installClient",
            minecraftRoot
        };

        _logger.LogInformation("Running Forge installer: java {Args}", string.Join(" ", arguments));

        var javaExe = FindJavaExecutable();
        if (string.IsNullOrWhiteSpace(javaExe))
        {
            _logger.LogError("No Java executable found to run Forge installer");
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
            _logger.LogError("Failed to start Forge installer process");
            return false;
        }

        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            _logger.LogError("Forge installer exited with code {ExitCode}. Stdout: {Stdout}. Stderr: {Stderr}",
                process.ExitCode, stdout, stderr);
            return false;
        }

        _logger.LogInformation("Forge installer completed successfully");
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
            if (fileName.Contains('*'))
            {
                // Pattern match
                foreach (var file in _fileSystem.EnumerateFiles(rootDir, fileName, recursive: true))
                {
                    return file;
                }
            }
            else
            {
                foreach (var file in _fileSystem.EnumerateFiles(rootDir, fileName, recursive: true))
                {
                    return file;
                }
            }
        }
        catch
        {
            // Ignore
        }
        return null;
    }
}

internal sealed class ForgeVersionInfo
{
    public required string MinecraftVersion { get; init; }
    public required string LoaderVersion { get; init; }
}