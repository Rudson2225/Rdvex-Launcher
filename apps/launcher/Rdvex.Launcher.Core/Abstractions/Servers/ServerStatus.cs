namespace Rdvex.Launcher.Core.Abstractions.Servers;

/// <summary>
/// Estado observado de um servidor da lista curada. Campos ausentes na
/// resposta ficam nulos; <see cref="IsOnline"/> e sempre conclusivo.
/// </summary>
public sealed record ServerStatus
{
    public required string Name { get; init; }

    public required string Address { get; init; }

    public int? Port { get; init; }

    public int? PlayersOnline { get; init; }

    public int? PlayersMax { get; init; }

    public string? Version { get; init; }

    public string? Motd { get; init; }

    public bool IsOnline { get; init; }

    /// <summary>Mediana de 3 conexoes TCP, em milissegundos; nulo se nenhuma respondeu.</summary>
    public int? PingMs { get; init; }

    public string? IconDataUri { get; init; }
}
