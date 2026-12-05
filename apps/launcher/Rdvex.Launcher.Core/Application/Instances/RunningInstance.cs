using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Instancia com processo Java vivo, seja lancada nesta sessao ou readotada de
/// um launcher anterior.
///
/// <para>
/// O <see cref="Handle"/> e do <see cref="LaunchService"/>: quem chama nao deve
/// dispoe-lo nem mata-lo. Encerrar o jogo e uma acao explicita
/// (<see cref="IProcessHandle.KillAsync"/>), nunca um efeito de shutdown.
/// </para>
/// </summary>
public sealed record RunningInstance
{
    public required string InstanceId { get; init; }

    public required int ProcessId { get; init; }

    public required DateTimeOffset StartedAtUtc { get; init; }

    public required string InstanceDirectory { get; init; }

    public required IProcessHandle Handle { get; init; }
}
