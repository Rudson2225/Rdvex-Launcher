using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RedeNerd.Launcher.Core.Abstractions;

namespace RedeNerd.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="IJavaManager"/>.
/// Detecta runtimes Java instalados no sistema.
/// </summary>
public sealed class LinuxJavaManager : IJavaManager
{
    private static readonly string[] JvmSearchPaths =
    [
        "/usr/lib/jvm",
        "/usr/java",
        "/opt/java",
        "/usr/local/java",
    ];

    public async Task<IReadOnlyList<JavaRuntime>> DetectRuntimesAsync(CancellationToken cancellationToken = default)
    {
        var runtimes = new List<JavaRuntime>();

        // 1. JAVA_HOME
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(javaHome))
        {
            var rt = await ProbeJavaHomeAsync(javaHome);
            if (rt != null)
            {
                runtimes.Add(rt);
            }
        }

        // 2. SDKMAN
        var sdkmanDir = Environment.GetEnvironmentVariable("SDKMAN_DIR");
        if (!string.IsNullOrEmpty(sdkmanDir))
        {
            var candidatesDir = Path.Combine(sdkmanDir, "candidates", "java");
            if (Directory.Exists(candidatesDir))
            {
                foreach (var dir in Directory.GetDirectories(candidatesDir))
                {
                    var rt = await ProbeJavaHomeAsync(dir);
                    if (rt != null)
                    {
                        runtimes.Add(rt);
                    }
                }
            }
        }

        // 3. Caminhos padrão do Linux
        foreach (var basePath in JvmSearchPaths)
        {
            if (!Directory.Exists(basePath))
            {
                continue;
            }

            foreach (var dir in Directory.GetDirectories(basePath))
            {
                var rt = await ProbeJavaHomeAsync(dir);
                if (rt != null)
                {
                    runtimes.Add(rt);
                }
            }
        }

        // 4. PATH - procurar java no PATH
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':');
        foreach (var dir in pathDirs)
        {
            var javaExe = Path.Combine(dir, "java");
            if (File.Exists(javaExe) && !runtimes.Any(r => r.ExecutablePath == javaExe))
            {
                var rt = await ProbeJavaExecutableAsync(javaExe);
                if (rt != null)
                {
                    runtimes.Add(rt);
                }
            }
        }

        // Deduplicar por caminho do executável
        var unique = runtimes
            .GroupBy(r => r.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(r => r.MajorVersion)
            .ThenBy(r => r.ExecutablePath)
            .ToList();

        return unique.AsReadOnly();
    }

    public async Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken = default)
    {
        var runtimes = await DetectRuntimesAsync(cancellationToken);

        // Filtrar por requisitos
        var candidates = runtimes.Where(r =>
        {
            if (requirement.MinimumMajor.HasValue && r.MajorVersion < requirement.MinimumMajor.Value)
            {
                return false;
            }

            if (requirement.MaximumMajor.HasValue && r.MajorVersion > requirement.MaximumMajor.Value)
            {
                return false;
            }

            if (requirement.Architecture.HasValue && r.Architecture != requirement.Architecture.Value)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(requirement.PreferredExecutablePath) &&
                !string.Equals(r.ExecutablePath, requirement.PreferredExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }).ToList();

        // Selecionar o menor major que satisfaz (mais próximo do requisito)
        return candidates
            .OrderBy(r => r.MajorVersion)
            .FirstOrDefault();
    }

    private static async Task<JavaRuntime?> ProbeJavaHomeAsync(string javaHome)
    {
        var binDir = Path.Combine(javaHome, "bin");
        var javaExe = Path.Combine(binDir, "java");
        if (!File.Exists(javaExe))
        {
            return null;
        }

        return await ProbeJavaExecutableAsync(javaExe, javaHome);
    }

    private static async Task<JavaRuntime?> ProbeJavaExecutableAsync(string javaExe, string? homeHint = null)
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

            var versionMatch = System.Text.RegularExpressions.Regex.Match(versionLine, @"""(\d+(?:\.\d+)*)""");
            if (!versionMatch.Success)
            {
                return null;
            }

            var versionStr = versionMatch.Groups[1].Value;
            var parts = versionStr.Split('.');
            if (parts.Length < 2)
            {
                return null;
            }

            var major = int.Parse(parts[0] == "1" && parts.Length >= 2 ? parts[1] : parts[0], System.Globalization.CultureInfo.InvariantCulture);

            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => ArchitectureKind.X64,
                Architecture.Arm64 => ArchitectureKind.Arm64,
                _ => ArchitectureKind.Unknown,
            };

            return new JavaRuntime
            {
                Id = Guid.NewGuid().ToString(),
                ExecutablePath = javaExe,
                VersionString = versionLine.Trim(),
                MajorVersion = major,
                Architecture = arch,
                Vendor = DetectVendor(stderr),
            };
        }
        catch
        {
            return null;
        }
    }

    private static string DetectVendor(string versionOutput)
    {
        var lower = versionOutput.ToLowerInvariant();
        if (lower.Contains("temurin") || lower.Contains("adoptium"))
        {
            return "Eclipse Adoptium";
        }

        if (lower.Contains("zulu"))
        {
            return "Azul Zulu";
        }

        if (lower.Contains("oracle"))
        {
            return "Oracle";
        }

        if (lower.Contains("openjdk"))
        {
            return "OpenJDK";
        }

        if (lower.Contains("ibm"))
        {
            return "IBM";
        }

        if (lower.Contains("amazon") || lower.Contains("corretto"))
        {
            return "Amazon Corretto";
        }

        if (lower.Contains("microsoft"))
        {
            return "Microsoft";
        }

        if (lower.Contains("sap"))
        {
            return "SAP";
        }

        return "Unknown";
    }
}
