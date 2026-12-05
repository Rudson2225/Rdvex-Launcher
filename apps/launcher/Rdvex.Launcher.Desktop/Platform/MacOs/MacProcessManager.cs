using System;

namespace Rdvex.Launcher.Desktop.Platform.MacOs;

/// <summary>
/// Implementação macOS de <see cref="Core.Abstractions.IProcessManager"/>.
/// Inicia o java diretamente; sem setsid (macOS não o traz por padrão).
/// </summary>
public sealed class MacProcessManager : ProcessManagerBase
{
    protected override string ExpectedExecutable => "java";

    protected override bool IsExpectedExecutable(string executablePath) =>
        executablePath.EndsWith("java", StringComparison.OrdinalIgnoreCase);
}
