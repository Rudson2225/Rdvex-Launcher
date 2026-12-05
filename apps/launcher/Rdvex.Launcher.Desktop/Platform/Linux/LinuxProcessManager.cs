using System;
using System.IO;

namespace Rdvex.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="Core.Abstractions.IProcessManager"/>.
/// Inicia o processo do Minecraft via java com classpath, natives e argumentos corretos.
///
/// <para>
/// No Linux o filho é iniciado através de <c>setsid</c> quando disponível: ele
/// ganha sessão/grupo próprios e não recebe SIGINT/SIGHUP do terminal do
/// launcher. A mecânica de pipes e readoção fica na base comum.
/// </para>
/// </summary>
public sealed class LinuxProcessManager : ProcessManagerBase
{
    private static readonly string[] SetsidCandidates = ["/usr/bin/setsid", "/bin/setsid"];

    protected override string ExpectedExecutable => "java";

    protected override bool IsExpectedExecutable(string executablePath) =>
        executablePath.EndsWith("java", StringComparison.OrdinalIgnoreCase);

    protected override string? ResolveSessionWrapper()
    {
        foreach (var candidate in SetsidCandidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
