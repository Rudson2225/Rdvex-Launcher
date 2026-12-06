using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions;

[assembly: InternalsVisibleTo("Rdvex.UnitTests")]

namespace Rdvex.Launcher.Desktop.Platform;

/// <summary>
/// Probe de JVM compartilhado pelos adapters desktop: executa <c>java -version</c>
/// e extrai major, vendor e arquitetura. Cada SO só informa onde procurar.
/// </summary>
internal static class JavaProbe
{
    public static async Task<JavaRuntime?> ProbeHomeAsync(string javaHome, string executableName)
    {
        var javaExe = Path.Combine(javaHome, "bin", executableName);
        if (!File.Exists(javaExe))
        {
            return null;
        }

        return await ProbeExecutableAsync(javaExe);
    }

    public static async Task<JavaRuntime?> ProbeExecutableAsync(string javaExe)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = javaExe,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return null;
            }

            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            var versionLine = stderr.Split('\n').FirstOrDefault(l => l.Contains("version"));
            if (versionLine == null)
            {
                return null;
            }

            var major = ParseMajorVersion(versionLine);
            if (major is null)
            {
                return null;
            }

            return CreateRuntime(javaExe, versionLine, stderr, major.Value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extrai o major de versões reais: <c>1.8.0_401</c> (Java 8), <c>17.0.9</c>,
    /// <c>17</c>, <c>21-ea</c> e <c>21.0.1+12-LTS</c>. Sufixos de build/opt não mudam o major.
    /// </summary>
    internal static int? ParseMajorVersion(string versionLine)
    {
        var match = Regex.Match(versionLine, @"""([^""]+)""");
        if (!match.Success)
        {
            return null;
        }

        var version = match.Groups[1].Value.Split('+')[0].Split('-')[0];
        var parts = version.Split('.');
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var first))
        {
            return null;
        }

        // Java 8 e anteriores: 1.8... — o major é o segundo componente.
        if (first == 1 && parts.Length >= 2
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var second))
        {
            return second;
        }

        return first;
    }

    internal static JavaRuntime CreateRuntime(string javaExe, string versionLine, string versionOutput, int major)
    {
        return new JavaRuntime
        {
            Id = Guid.NewGuid().ToString(),
            ExecutablePath = javaExe,
            VersionString = versionLine.Trim(),
            MajorVersion = major,
            // shortcut: a arquitetura da JVM exigiria outro processo
            // (-XshowSettings:properties); o probe não paga esse custo. Unknown é
            // honesto e o selector ignora Unknown em vez de comparar errado.
            Architecture = ArchitectureKind.Unknown,
            Vendor = DetectVendor(versionOutput),
        };
    }

    /// <summary>Menor major que satisfaz o requisito, como o Core espera.</summary>
    public static JavaRuntime? Select(IReadOnlyList<JavaRuntime> runtimes, JavaRequirement requirement)
    {
        return runtimes
            .Where(r =>
                (!requirement.MinimumMajor.HasValue || r.MajorVersion >= requirement.MinimumMajor.Value) &&
                (!requirement.MaximumMajor.HasValue || r.MajorVersion <= requirement.MaximumMajor.Value) &&
                (!requirement.Architecture.HasValue || r.Architecture == requirement.Architecture.Value) &&
                (string.IsNullOrEmpty(requirement.PreferredExecutablePath) ||
                 string.Equals(r.ExecutablePath, requirement.PreferredExecutablePath, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.MajorVersion)
            .FirstOrDefault();
    }

    public static IReadOnlyList<JavaRuntime> Deduplicate(IEnumerable<JavaRuntime> runtimes)
    {
        return runtimes
            .GroupBy(r => r.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(r => r.MajorVersion)
            .ThenBy(r => r.ExecutablePath)
            .ToList()
            .AsReadOnly();
    }

    // Distribuidoras antes do fallback "openjdk": todas aparecem junto de
    // "OpenJDK" no stderr, então a ordem é o que identifica o vendor real.
    internal static string DetectVendor(string versionOutput)
    {
        var lower = versionOutput.ToLowerInvariant();
        if (lower.Contains("microsoft"))
        {
            return "Microsoft";
        }

        if (lower.Contains("amazon") || lower.Contains("corretto"))
        {
            return "Amazon Corretto";
        }

        if (lower.Contains("sap"))
        {
            return "SAP";
        }

        if (lower.Contains("azul") || lower.Contains("zulu"))
        {
            return "Azul Zulu";
        }

        if (lower.Contains("temurin") || lower.Contains("adoptium"))
        {
            return "Eclipse Adoptium";
        }

        if (lower.Contains("graalvm"))
        {
            return "GraalVM";
        }

        if (lower.Contains("liberica"))
        {
            return "Liberica";
        }

        if (lower.Contains("oracle"))
        {
            return "Oracle";
        }

        if (lower.Contains("ibm"))
        {
            return "IBM";
        }

        if (lower.Contains("openjdk"))
        {
            return "OpenJDK";
        }

        return "Unknown";
    }
}
