using System;
using System.IO;
using System.Runtime.InteropServices;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.Platform.MacOs;

/// <summary>
/// Implementação macOS de <see cref="IPlatform"/>.
/// Fornece identidade, capacidades e diretórios específicos do macOS.
/// </summary>
public sealed class MacPlatform : IPlatform
{
    public OperatingSystemKind OperatingSystem => OperatingSystemKind.MacOs;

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
            | PlatformCapability.CaseSensitivePaths;

        return (supported & capability) != 0;
    }

    public string GetDirectory(PlatformDirectory directory) => directory switch
    {
        // Diretorios base: o nome do launcher e acrescentado pelo DefaultPathProvider.
        PlatformDirectory.ApplicationData => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support"),
        PlatformDirectory.Cache => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Caches"),
        PlatformDirectory.Temporary => Path.GetTempPath(),
        _ => throw new ArgumentOutOfRangeException(nameof(directory), directory, "Diretório de plataforma desconhecido."),
    };

    public string? OperatingSystemVersion => RuntimeInformation.OSDescription;
}
