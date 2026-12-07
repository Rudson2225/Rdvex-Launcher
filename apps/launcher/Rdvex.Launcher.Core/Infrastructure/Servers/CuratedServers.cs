namespace Rdvex.Launcher.Core.Infrastructure.Servers;

/// <summary>Servidor fixo da lista curada, sem consulta a uma API de catalogo.</summary>
public sealed record CuratedServer
{
    public required string Name { get; init; }

    public required string Host { get; init; }

    /// <summary>Porta quando nao for a 25565; nula usa a porta padrao/descoberta.</summary>
    public int? Port { get; init; }
}

/// <summary>
/// Lista curada de servidores publicos conhecidos.
///
/// <para>
/// Nao existe lista publica geral sem API key; esta lista e estatica e
/// pequena de proposito. Os hosts foram verificados contra o mcsrvstat; um
/// servidor que sair do ar continua na lista e aparece offline.
/// </para>
/// </summary>
public static class CuratedServers
{
    public static IReadOnlyList<CuratedServer> All { get; } =
    [
        new() { Name = "Hypixel", Host = "play.hypixel.net" },
        new() { Name = "CubeCraft", Host = "play.cubecraft.net" },
        new() { Name = "Wynncraft", Host = "play.wynncraft.com" },
        new() { Name = "Purple Prison", Host = "play.purpleprison.net" },
        new() { Name = "Minehut", Host = "play.minehut.com" },
        new() { Name = "2b2t", Host = "2b2t.org" },
        new() { Name = "GommeHD", Host = "gommehd.net" },
        new() { Name = "MCC Island", Host = "play.mccisland.net" },
    ];
}
