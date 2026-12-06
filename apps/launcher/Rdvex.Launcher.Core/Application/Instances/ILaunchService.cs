using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Contexto para lançar uma instância.
/// </summary>
public sealed record InstanceLaunchContext
{
    public required string InstanceId { get; init; }
    public required string InstanceName { get; init; }
    public required LauncherManifest Manifest { get; init; }
    public string? JavaPath { get; init; }
    public string? AdditionalArguments { get; init; }

    /// <summary>Atalho legado: define -Xmx e -Xms = metade. Os campos Min/Max tem precedencia.</summary>
    public int? MemoryMb { get; init; }

    /// <summary>Memoria inicial da JVM (-Xms), em MB. Nulo usa o atalho <see cref="MemoryMb"/> ou omite.</summary>
    public int? MinimumMemoryMb { get; init; }

    /// <summary>Memoria maxima da JVM (-Xmx), em MB. Nulo usa o atalho <see cref="MemoryMb"/> ou omite.</summary>
    public int? MaximumMemoryMb { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrEmpty(InstanceId);
        ArgumentException.ThrowIfNullOrEmpty(InstanceName);
        ArgumentNullException.ThrowIfNull(Manifest);

        ValidateMemory(nameof(MemoryMb), MemoryMb);
        ValidateMemory(nameof(MinimumMemoryMb), MinimumMemoryMb);
        ValidateMemory(nameof(MaximumMemoryMb), MaximumMemoryMb);

        if (MinimumMemoryMb is { } minimum && MaximumMemoryMb is { } maximum && minimum > maximum)
        {
            throw new ArgumentException(
                $"Memoria minima ({minimum} MB) nao pode ser maior que a maxima ({maximum} MB).",
                nameof(MinimumMemoryMb));
        }
    }

    private static void ValidateMemory(string name, int? value)
    {
        if (value is <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "Memoria deve ser positiva em MB.");
        }
    }
}

/// <summary>
/// Resultado do lançamento de uma instância.
/// </summary>
public sealed record InstanceLaunchResult
{
    public required bool Success { get; init; }
    public long? ProcessId { get; init; }
    public string? ErrorMessage { get; init; }
    public LauncherErrorCode? ErrorCode { get; init; }
}

/// <summary>
/// Serviço de lançamento de instâncias.
/// RECONSTRUÍDO (CHECKPOINT 4, causa #1): o corpo original estava truncado
/// (fragmento PhotoRec f131321032 com brace=-3). Os records
/// InstanceLaunchContext/InstanceLaunchResult e a assinatura LaunchAsync são
/// RECUPERADOS do fragmento; StopAsync/GetStatusAsync NÃO têm evidência no
/// Launcher.Core (só existem no ILaunchService de Application) e foram
/// omitidos — interface mínima comprovada.
/// </summary>
public interface ILaunchService
{
    Task<InstanceLaunchResult> LaunchAsync(InstanceLaunchContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Le os <c>instance.lock</c> de todas as instancias e decide, por PID:
    /// readotar o processo vivo (sem reiniciar a JVM), remover o lock de um PID
    /// morto, remover um lock corrompido e recusar um PID reciclado.
    /// </summary>
    Task<IReadOnlyList<InstanceReconciliation>> ReconcileOrphanedInstancesAsync(CancellationToken cancellationToken = default);
}
