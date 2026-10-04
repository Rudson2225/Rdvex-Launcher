using System;
using System.IO;
using System.Runtime.InteropServices;
using RedeNerd.Launcher.Core.Abstractions;

namespace RedeNerd.Launcher.Desktop.Platform.Linux;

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
        PlatformDirectory.Cache => GetCacheDirectory(),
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
        if (!string.IsNullOrEmpty(dataHome))
        {
            return Path.Combine(dataHome, "rede-nerd-launcher");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "rede-nerd-launcher");
    }

    private static string GetCacheDirectory()
    {
        var cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (!string.IsNullOrEmpty(cacheHome))
        {
            return Path.Combine(cacheHome, "rede-nerd-launcher");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".cache", "rede-nerd-launcher");
    }
}
