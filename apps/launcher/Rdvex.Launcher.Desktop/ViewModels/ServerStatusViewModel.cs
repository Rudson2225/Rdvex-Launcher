using System.Globalization;
using Rdvex.Launcher.Core.Abstractions.Servers;

namespace Rdvex.Launcher.Desktop.ViewModels;

public sealed class ServerStatusViewModel
{
    public ServerStatusViewModel(ServerStatus status)
    {
        Status = status;
        Name = status.Name;
        Address = status.Address;
        Port = status.Port ?? 25565;
        HostPort = $"{status.Address}:{Port}";
        PlayersText = status.PlayersOnline.HasValue && status.PlayersMax.HasValue
            ? $"{status.PlayersOnline}/{status.PlayersMax}"
            : status.PlayersOnline.HasValue
                ? status.PlayersOnline.Value.ToString(CultureInfo.InvariantCulture)
                : "—";
        Version = string.IsNullOrWhiteSpace(status.Version) ? "—" : status.Version;
        Motd = string.IsNullOrWhiteSpace(status.Motd) ? string.Empty : status.Motd.Trim();
        PingText = status.PingMs.HasValue ? $"{status.PingMs.Value} ms" : "—";
        IsOnline = status.IsOnline;
        IsOffline = !status.IsOnline;
        StatusText = status.IsOnline ? "Online" : "Offline";
        IconDataUri = status.IconDataUri;
        HasIcon = !string.IsNullOrWhiteSpace(status.IconDataUri);
    }

    public ServerStatus Status { get; }
    public string Name { get; }
    public string Address { get; }
    public int Port { get; }
    public string HostPort { get; }
    public string PlayersText { get; }
    public string Version { get; }
    public string Motd { get; }
    public string PingText { get; }
    public bool IsOnline { get; }
    public bool IsOffline { get; }
    public string StatusText { get; }
    public string? IconDataUri { get; }
    public bool HasIcon { get; }
    public bool HasMotd => !string.IsNullOrWhiteSpace(Motd);

    public string MultiplayerAddress => Address;
    public int MultiplayerPort => Port;
}
