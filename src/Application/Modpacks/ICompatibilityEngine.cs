using System;
using System.Collections.Generic;
using System.Linq;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Domain.Instances;
using RedeNerd.Application.Instances;

namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Avalia a compatibilidade de uma instância/modpack com o ambiente de execução.
///
/// O motor verifica:
/// - Versão do Minecraft
/// - Loader (Forge, Fabric, NeoForge, etc.)
/// - Versão do Java necessária vs disponível
/// - Sistema operacional e arquitetura
/// - Conflitos de mods conhecidos
///
/// O resultado é um veredito claro (Compatible, Warning, Incompatible, Unknown)
/// com diagnósticos em linguagem natural para o jogador.
/// </summary>
public interface ICompatibilityEngine
{
    /// <summary>
    /// Avalia a compatibilidade de uma instância com o ambiente atual.
    /// </summary>
    Task<CompatibilityEvaluation> EvaluateAsync(
        LauncherInstance instance,
        IReadOnlyList<JavaRuntimeInfo> availableRuntimes,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Avalia a compatibilidade de uma versão de modpack antes de instalar.
    /// </summary>
    Task<CompatibilityEvaluation> EvaluateModpackAsync(
        ModpackVersion version,
        IReadOnlyList<JavaRuntimeInfo> availableRuntimes,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resultado de uma avaliação de compatibilidade.
/// </summary>
public sealed record CompatibilityEvaluation
{
    public required CompatibilityVerdict Verdict { get; init; }
    public required IReadOnlyList<CompatibilityCheck> Checks { get; init; }
    public required string Summary { get; init; }
}

/// <summary>
/// Veredito final de compatibilidade.
/// </summary>
public enum CompatibilityVerdict
{
    Compatible = 0,
    Warning = 1,
    Incompatible = 2,
    Unknown = 3
}

/// <summary>
/// Um check individual de compatibilidade.
/// </summary>
public sealed record CompatibilityCheck
{
    public required string Category { get; init; }
    public required CompatibilityVerdict Verdict { get; init; }
    public required string Message { get; init; }
    public string? Details { get; init; }
    public string? Remedy { get; init; }
}