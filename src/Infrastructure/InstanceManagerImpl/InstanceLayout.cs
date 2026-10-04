using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// The single place that decides where an instance's parts live.
/// </summary>
/// <remarks>
/// Two rules keep every component agreeing with the others (ARCHITECTURE §6):
///
/// <list type="number">
/// <item>A manifest path is relative to the <b>game directory</b>, never to the instance
/// root. <c>mods/x.jar</c> lives at <c>instances/&lt;id&gt;/.minecraft/mods/x.jar</c> — the
/// layout Minecraft itself requires, and the one LaunchService, ModManager and BackupService
/// already assume.</item>
/// <item>Staging happens <b>outside</b> the live instance. Nothing in
/// <c>instances/&lt;id&gt;</c> changes until the swap, so a failed install cannot leave half
/// a modpack behind (ARCHITECTURE §6.1).</item>
/// </list>
/// </remarks>
internal static class InstanceLayout
{
    public const string InstancesDirectoryName = "instances";

    /// <summary>Staging lives beside <c>instances/</c>, never inside it: a half-built
    /// directory there would be listed as if it were an installed modpack.</summary>
    public const string StagingDirectoryName = "staging";

    public const string MinecraftDirectoryName = ".minecraft";

    public const string ManifestFileName = "instance.json";

    /// <summary>Owned by the player. Carried across an update and never reported as unexpected.</summary>
    public static readonly string[] PlayerDataDirectories = ["saves", "screenshots"];

    /// <summary>Produced by the game at runtime. Not pack content, not worth reporting.</summary>
    public static readonly string[] TransientDirectories = ["logs", "crash-reports"];

    public static string InstancesRoot(string basePath) =>
        Path.Combine(basePath, InstancesDirectoryName);

    public static string InstancePath(string basePath, string instanceId) =>
        Path.Combine(InstancesRoot(basePath), instanceId);

    public static string StagingPath(string basePath, string instanceId, string purpose) =>
        Path.Combine(basePath, StagingDirectoryName, $"{instanceId}.{purpose}");

    /// <summary>The directory Minecraft is pointed at.</summary>
    public static string MinecraftRoot(string instanceOrStagingPath) =>
        Path.Combine(instanceOrStagingPath, MinecraftDirectoryName);

    /// <summary>Same, addressed the way every component addresses an instance.</summary>
    public static string MinecraftRoot(string basePath, string instanceId) =>
        MinecraftRoot(InstancePath(basePath, instanceId));

    /// <summary>Resolves a manifest path against an instance or a staging tree.</summary>
    public static string FileFor(string instanceOrStagingPath, string manifestRelativePath) =>
        Path.Combine(MinecraftRoot(instanceOrStagingPath), manifestRelativePath);

    /// <summary>
    /// Content under <c>.minecraft/</c> that the manifest does not declare and that is not
    /// player data. Reported relative to the game directory, so an entry can be compared
    /// directly against a manifest path.
    /// </summary>
    public static IReadOnlyList<string> FindUnexpectedFiles(
        string instanceOrStagingPath,
        IFileSystem fileSystem,
        IReadOnlyList<string> declaredPaths)
    {
        var minecraftRoot = MinecraftRoot(instanceOrStagingPath);
        if (!fileSystem.DirectoryExists(minecraftRoot))
        {
            return [];
        }

        var declared = new HashSet<string>(declaredPaths, StringComparer.OrdinalIgnoreCase);
        var unexpected = new List<string>();

        foreach (var file in fileSystem.EnumerateFiles(minecraftRoot, "*", recursive: true))
        {
            var relative = Path.GetRelativePath(minecraftRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (IsPlayerOwned(relative) || declared.Contains(relative))
            {
                continue;
            }

            unexpected.Add(relative);
        }

        unexpected.Sort(StringComparer.Ordinal);
        return unexpected;
    }

    private static bool IsPlayerOwned(string relativeUnderMinecraft)
    {
        var separator = relativeUnderMinecraft.IndexOf('/');
        var topLevel = separator < 0 ? relativeUnderMinecraft : relativeUnderMinecraft[..separator];

        return PlayerDataDirectories.Contains(topLevel, StringComparer.OrdinalIgnoreCase)
            || TransientDirectories.Contains(topLevel, StringComparer.OrdinalIgnoreCase);
    }
}
