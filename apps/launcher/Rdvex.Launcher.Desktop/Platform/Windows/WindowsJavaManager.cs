using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.Platform.Windows;

/// <summary>
/// Implementação Windows de <see cref="IJavaManager"/>.
/// Detecta runtimes Java em JAVA_HOME, PATH e nas pastas de instalação usuais.
/// </summary>
public sealed class WindowsJavaManager : IJavaManager
{
    private const string JavaExecutable = "java.exe";

    public async Task<IReadOnlyList<JavaRuntime>> DetectRuntimesAsync(CancellationToken cancellationToken = default)
    {
        var runtimes = new List<JavaRuntime>();

        // 1. JAVA_HOME
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(javaHome))
        {
            AddIfFound(runtimes, await JavaProbe.ProbeHomeAsync(javaHome, JavaExecutable));
        }

        // 2. PATH
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        foreach (var dir in pathDirs)
        {
            var javaExe = Path.Combine(dir, JavaExecutable);
            if (File.Exists(javaExe) && !runtimes.Any(r => r.ExecutablePath == javaExe))
            {
                AddIfFound(runtimes, await JavaProbe.ProbeExecutableAsync(javaExe));
            }
        }

        // 3. Instalações padrão (Oracle, Adoptium, Microsoft)
        foreach (var dir in EnumerateStandardHomes())
        {
            AddIfFound(runtimes, await JavaProbe.ProbeHomeAsync(dir, JavaExecutable));
        }

        return JavaProbe.Deduplicate(runtimes);
    }

    public async Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken = default)
    {
        var runtimes = await DetectRuntimesAsync(cancellationToken);
        return JavaProbe.Select(runtimes, requirement);
    }

    private static IEnumerable<string> EnumerateStandardHomes()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        (string BasePath, string Pattern)[] searchRoots =
        [
            (Path.Combine(programFiles, "Java"), "*"),
            (Path.Combine(programFiles, "Eclipse Adoptium"), "*"),
            (Path.Combine(programFiles, "Microsoft"), "jdk-*"),
            (Path.Combine(localAppData, "Programs", "Eclipse Adoptium"), "*"),
        ];

        foreach (var (basePath, pattern) in searchRoots)
        {
            if (!Directory.Exists(basePath))
            {
                continue;
            }

            foreach (var dir in Directory.GetDirectories(basePath, pattern))
            {
                yield return dir;
            }
        }
    }

    private static void AddIfFound(List<JavaRuntime> runtimes, JavaRuntime? runtime)
    {
        if (runtime != null)
        {
            runtimes.Add(runtime);
        }
    }
}
