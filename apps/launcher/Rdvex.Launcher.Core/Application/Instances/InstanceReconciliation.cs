namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>O que aconteceu com o lock de uma instancia durante a reconciliacao.</summary>
public enum InstanceReconciliationState
{
    /// <summary>Processo vivo e confiavel: foi readotado, sem reiniciar a JVM.</summary>
    Running = 0,

    /// <summary>Processo nao existe mais: o lock foi removido.</summary>
    Removed = 1,

    /// <summary>Lock ilegivel/invalido: foi removido e o motivo foi logado.</summary>
    Corrupt = 2,

    /// <summary>
    /// O PID existe, mas o processo comecou depois do lock — numero reciclado pelo
    /// SO. O lock foi removido em vez de readotar um processo alheio.
    /// </summary>
    Recycled = 3,

    /// <summary>Nao foi possivel inspecionar o PID (erro do adapter); o lock foi preservado.</summary>
    Unknown = 4,
}

/// <summary>
/// Resultado por instancia de <c>ReconcileOrphanedInstancesAsync</c>. A lista
/// inteira e o relatorio; uma instancia com problema nunca impede as outras.
/// </summary>
public sealed record InstanceReconciliation
{
    public required string InstanceId { get; init; }

    public required InstanceReconciliationState State { get; init; }

    public int? ProcessId { get; init; }

    public string? Detail { get; init; }
}
