using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Core.Application.Instances;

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
    public int? MemoryMb { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrEmpty(InstanceId);
        ArgumentException.ThrowIfNullOrEmpty(InstanceName);
        ArgumentNullException.ThrowIfNull(Manifest);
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
}