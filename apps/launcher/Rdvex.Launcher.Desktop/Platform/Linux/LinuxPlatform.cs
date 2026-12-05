using System;
using System.IO;
using System.Runtime.InteropServices;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="IPlatform"/>.
/// Fornece identidade, capacidades e diretórios específicos do Linux.
/// </summary>
public sealed class LinuxPlatform : IPlatform
{
    public OperatingSystemKind OperatingSystem => OperatingSystemKind.Linux;

    public ArchitectureKind Architecture => RuntimeInformation.OSArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => ArchitectureKind.X64,
        System.Runtime.InteropServices.Architecture.Arm64 => ArchitectureKind.Arm64,
        _ => ArchitectureKind.Unknown,
    };

    public bool HasCapability(PlatformCapability capability)
    {
        var supported = PlatformCapability.ProcessExecution
            | PlatformCapability.ExternalLinks
            | PlatformCapability.HardLinks
            | PlatformCapability.CaseSensitivePaths;

        return (supported & capability) != 0;
    }

    public string GetDirectory(PlatformDirectory directory) => directory switch
    {
        PlatformDirectory.ApplicationData => GetDataRoot(),
        PlatformDirectory.Cache => GetCacheRoot(),
        PlatformDirectory.Temporary => Path.GetTempPath(),
        _ => throw new ArgumentOutOfRangeException(nameof(directory), directory, "Diretório de plataforma desconhecido."),
    };

    public string? OperatingSystemVersion
    {
        get
        {
            try
            {
                if (File.Exists("/etc/os-release"))
                {
                    var lines = File.ReadAllLines("/etc/os-release");
                    var pretty = lines.FirstOrDefault(l => l.StartsWith("PRETTY_NAME=", StringComparison.Ordinal));
                    if (pretty != null)
                    {
                        return pretty.Split('=', 2)[1].Trim('"');
                    }
                }
            }
            catch { }
            return RuntimeInformation.OSDescription;
        }
    }

    private static string GetDataRoot()
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dataHome = Path.Combine(home, ".local", "share");
        }

        // O DefaultPathProvider acrescenta o nome do launcher. O layout antigo era
        // <dataHome>/rdvex-launcher/RdvexLauncher; se ele existe, devolve a base que
        // reproduz esse caminho. Cache novo fica no XDG_CACHE_HOME.
        var legacyRoot = Path.Combine(dataHome, "rdvex-launcher", "RdvexLauncher");
        return Directory.Exists(legacyRoot)
            ? Path.Combine(dataHome, "rdvex-launcher")
            : dataHome;
    }

    private static string GetCacheRoot()
    {
        var cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (!string.IsNullOrEmpty(cacheHome))
        {
            return cacheHome;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".cache");
    }
}
