using RedeNerd.Launcher.Core.Domain.Paths;

namespace RedeNerd.Launcher.Core.Domain.Instances;

/// <summary>
/// Forma em disco de uma instancia. Fixa e documentada para que nenhuma parte
/// do Core precise "adivinhar" a arquitetura da pasta:
///
/// <code>
/// instances/
///   &lt;instance-id&gt;/
///     instance.json          ← manifest (fonte unica de verdade)
///     .minecraft/            ← mods/ config/ resourcepacks/ shaderpacks/ saves/ logs/
///     .rn/                   ← staging, journal e rollback (interno, protegido)
///   .staging/&lt;instance-id&gt;/ ← instalacao nova, fora da instancia final
/// </code>
///
/// O staging fica fora do diretorio final de proposito: mover
/// <c>.staging/&lt;id&gt;</c> → <c>&lt;id&gt;</c> e uma operacao de diretorio
/// unica, e uma instalacao que falhou nunca chega perto do caminho final.
/// </summary>
public static class InstanceLayout
{
    public const string ManifestFileName = "instance.json";

    public const string MinecraftDirectoryName = ".minecraft";

    public const string InternalDirectoryName = ".rn";

    public const string InstancesDirectoryName = "instances";

    public const string StagingDirectoryName = ".staging";

    public const string StagingUpdateDirectoryName = "staging-update";

    public const string StagingRepairDirectoryName = "staging-repair";

    public const string RollbackDirectoryName = "rollback";

    public const string JournalFileName = "journal.json";

    public static string GetManifestPath(string instanceDirectory) =>
        Path.Combine(instanceDirectory, ManifestFileName);

    public static string GetMinecraftDirectory(string instanceDirectory) =>
        Path.Combine(instanceDirectory, MinecraftDirectoryName);

    /// <summary>Diretorio interno (staging/journal/rollback) de uma instancia ja existente.</summary>
    public static string GetInternalDirectory(string instanceDirectory) =>
        Path.Combine(instanceDirectory, InternalDirectoryName);

    public static string GetStagingDirectory(string instancesRoot, string instanceId) =>
        Path.Combine(instancesRoot, StagingDirectoryName, instanceId);

    public static string GetStagingDirectoryInsideInstance(string instanceDirectory, string leaf) =>
        Path.Combine(GetInternalDirectory(instanceDirectory), leaf);

    /// <summary>Resolve um caminho do manifest dentro da instancia, com prova de nao-escape.</summary>
    public static string ResolveFile(string instanceDirectory, string relativePath) =>
        PathRule.ResolveUnder(instanceDirectory, relativePath);
}
