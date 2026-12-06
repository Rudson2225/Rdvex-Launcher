using System;
using System.IO;
using System.Runtime.InteropServices;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.Platform.Windows;

/// <summary>
/// Implementação Windows de <see cref="IPlatform"/>.
/// Fornece identidade, capacidades e diretórios específicos do Windows.
/// </summary>
public sealed class WindowsPlatform : IPlatform
{
    public OperatingSystemKind OperatingSystem => OperatingSystemKind.Windows;

    public ArchitectureKind Architecture => RuntimeInformation.OSArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => ArchitectureKind.X64,
        System.Runtime.InteropServices.Architecture.X86 => ArchitectureKind.X86,
        System.Runtime.InteropServices.Architecture.Arm64 => ArchitectureKind.Arm64,
        _ => ArchitectureKind.Unknown,
    };

    public bool HasCapability(PlatformCapability capability)
    {
        // NTFS não distingue maiúsculas/minúsculas; não existe flag "case-insensitive",
        // a ausência de CaseSensitivePaths é como o Core enxerga isso.
        var supported = PlatformCapability.ProcessExecution
            | PlatformCapability.ExternalLinks;

        return (supported & capability) != 0;
    }

    public string GetDirectory(PlatformDirectory directory) => directory switch
    {
        // Diretorios base: o nome do launcher e acrescentado pelo DefaultPathProvider.
        PlatformDirectory.ApplicationData =>
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        PlatformDirectory.Cache =>
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        PlatformDirectory.Temporary => Path.GetTempPath(),
        _ => throw new ArgumentOutOfRangeException(nameof(directory), directory, "Diretório de plataforma desconhecido."),
    };

    public string? OperatingSystemVersion => Environment.OSVersion.VersionString;
}
