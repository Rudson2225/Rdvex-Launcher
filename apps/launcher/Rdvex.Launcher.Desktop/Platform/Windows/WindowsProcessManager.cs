using System;
using System.Collections.Generic;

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

    /// <summary>
    /// O classpath do Minecraft (centenas de jars) pode passar do limite de
    /// 32767 caracteres do CreateProcess. Acima de 30k, o par <c>-cp</c> vira um
    /// argument file que o próprio Java lê.
    /// </summary>
    protected override IReadOnlyList<string> PrepareArguments(
        IReadOnlyList<string> arguments,
        out string? cleanupFile) =>
        ArgFileWriter.Apply(arguments, out cleanupFile);
}
