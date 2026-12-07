using System;
using System.IO;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>Runtime Java detectado pelo Core ou escolhido manualmente.</summary>
public sealed class JavaRuntimeItemViewModel
{
    public JavaRuntimeItemViewModel(JavaRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ExecutablePath = runtime.ExecutablePath;
        Vendor = runtime.Vendor ?? "Desconhecido";
        VendorDisplay = FormatVendor(runtime.Vendor);
        MajorVersion = runtime.MajorVersion;
        VersionText = FirstLine(runtime.VersionString);
        IsManual = false;

        var name = VendorDisplay.Length > 0 ? VendorDisplay : "Java";
        DisplayText = $"{name} {runtime.MajorVersion} ({VersionText})";
    }

    public JavaRuntimeItemViewModel(string manualExecutablePath)
    {
        ExecutablePath = manualExecutablePath;
        Vendor = "Manual";
        VendorDisplay = "Manual";
        MajorVersion = 0;
        VersionText = "selecionado manualmente";
        IsManual = true;
        DisplayText = $"Manual ({Path.GetFileName(manualExecutablePath)})";
    }

    public string DisplayText { get; }

    public string VersionText { get; }

    public string ExecutablePath { get; }

    public string Vendor { get; }

    public string VendorDisplay { get; }

    public int MajorVersion { get; }

    public bool IsManual { get; }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "versao desconhecida";
        }

        var line = text.Split('\n')[0].Trim();
        return line.Length > 0 ? line : "versao desconhecida";
    }

    private static string FormatVendor(string? vendor) => vendor switch
    {
        null or "" or "Unknown" => string.Empty,
        "Eclipse Adoptium" => "Temurin",
        _ => vendor,
    };
}
