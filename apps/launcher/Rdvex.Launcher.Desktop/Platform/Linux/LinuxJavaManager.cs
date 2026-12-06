using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="IJavaManager"/>.
/// Detecta runtimes Java instalados no sistema.
/// </summary>
public sealed class LinuxJavaManager : IJavaManager
{
    private const string JavaExecutable = "java";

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
            AddIfFound(runtimes, await JavaProbe.ProbeHomeAsync(javaHome, JavaExecutable));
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
                    AddIfFound(runtimes, await JavaProbe.ProbeHomeAsync(dir, JavaExecutable));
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
                AddIfFound(runtimes, await JavaProbe.ProbeHomeAsync(dir, JavaExecutable));
            }
        }

        // 4. PATH - procurar java no PATH
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        foreach (var dir in pathDirs)
        {
            var javaExe = Path.Combine(dir, JavaExecutable);
            if (File.Exists(javaExe) && !runtimes.Any(r => r.ExecutablePath == javaExe))
            {
                AddIfFound(runtimes, await JavaProbe.ProbeExecutableAsync(javaExe));
            }
        }

        return JavaProbe.Deduplicate(runtimes);
    }

    public async Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken = default)
    {
        var runtimes = await DetectRuntimesAsync(cancellationToken);
        return JavaProbe.Select(runtimes, requirement);
    }

    private static void AddIfFound(List<JavaRuntime> runtimes, JavaRuntime? runtime)
    {
        if (runtime != null)
        {
            runtimes.Add(runtime);
        }
    }
}
