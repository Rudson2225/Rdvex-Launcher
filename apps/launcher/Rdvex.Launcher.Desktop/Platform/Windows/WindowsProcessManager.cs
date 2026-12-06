using System;

namespace Rdvex.Launcher.Desktop.Platform.Windows;

/// <summary>
/// Implementação Windows de <see cref="Core.Abstractions.IProcessManager"/>.
/// Sem setsid: o filho é iniciado diretamente pelo <c>Process.Start</c>.
/// </summary>
public sealed class WindowsProcessManager : ProcessManagerBase
{
    protected override string ExpectedExecutable => "java.exe ou javaw.exe";

    protected override bool IsExpectedExecutable(string executablePath) =>
        executablePath.EndsWith("java.exe", StringComparison.OrdinalIgnoreCase) ||
        executablePath.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase);
}
