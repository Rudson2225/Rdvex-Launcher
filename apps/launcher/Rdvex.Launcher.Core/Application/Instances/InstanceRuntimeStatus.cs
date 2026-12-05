namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Estado de execucao de uma instancia: se a JVM esta viva e, quando esta, qual
/// PID e quando comecou. Nao e o estado de instalacao (Ready/Error/Busy) nem o
/// manifest: aqui a pergunta e so "o jogo esta rodando agora?".
/// </summary>
public sealed record InstanceRuntimeStatus
{
    public required string InstanceId { get; init; }

    public required bool IsRunning { get; init; }

    /// <summary>PID da JVM; nulo quando a instancia esta parada.</summary>
    public int? ProcessId { get; init; }

    /// <summary>Inicio da JVM; nulo quando a instancia esta parada.</summary>
    public DateTimeOffset? StartedAtUtc { get; init; }
}
