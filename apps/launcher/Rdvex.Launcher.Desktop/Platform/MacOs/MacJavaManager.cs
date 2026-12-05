using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Desktop.Platform.MacOs;

/// <summary>
/// Implementação macOS de <see cref="IJavaManager"/>.
/// Detecta runtimes em JAVA_HOME, PATH, JavaVirtualMachines e Homebrew.
/// </summary>
public sealed class MacJavaManager : IJavaManager
{
    private const string JavaExecutable = "java";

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

        // 3. Instalações padrão (Oracle/Adoptium/Zulu e Homebrew)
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
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string[] javaVirtualMachinesRoots =
        [
            "/Library/Java/JavaVirtualMachines",
            Path.Combine(userProfile, "Library", "Java", "JavaVirtualMachines"),
        ];

        foreach (var root in javaVirtualMachinesRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var bundle in Directory.GetDirectories(root))
            {
                yield return Path.Combine(bundle, "Contents", "Home");
            }
        }

        string[] homebrewRoots = ["/opt/homebrew/opt", "/usr/local/opt"];
        foreach (var root in homebrewRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var opt in Directory.GetDirectories(root, "openjdk*"))
            {
                yield return Path.Combine(opt, "libexec", "openjdk.jdk", "Contents", "Home");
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
