using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Desktop.Platform.Linux;
using Rdvex.Launcher.Desktop.Platform.MacOs;
using Rdvex.Launcher.Desktop.Platform.Windows;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// <c>IPlatform</c> entrega o diretorio BASE da categoria. Quem acrescenta o
/// nome do launcher e o <c>DefaultPathProvider</c>, uma unica vez.
/// </summary>
public sealed class PlatformDirectoryTests
{
    [Fact]
    public void Windows_nao_inclui_o_nome_do_launcher()
    {
        var platform = new WindowsPlatform();

        platform.GetDirectory(PlatformDirectory.ApplicationData)
            .Should().Be(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        platform.GetDirectory(PlatformDirectory.Cache)
            .Should().Be(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    [Fact]
    public void Mac_nao_inclui_o_nome_do_launcher()
    {
        var platform = new MacPlatform();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        platform.GetDirectory(PlatformDirectory.ApplicationData)
            .Should().Be(Path.Combine(home, "Library", "Application Support"));
        platform.GetDirectory(PlatformDirectory.Cache)
            .Should().Be(Path.Combine(home, "Library", "Caches"));
    }

    [Fact]
    public void Linux_nao_inclui_o_nome_do_launcher()
    {
        var platform = new LinuxPlatform();

        platform.GetDirectory(PlatformDirectory.ApplicationData)
            .Should().Be(LinuxDataBase());
        platform.GetDirectory(PlatformDirectory.Cache)
            .Should().Be(LinuxCacheBase());
    }

    private static string LinuxDataBase()
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome))
        {
            dataHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share");
        }

        // Compatibilidade: o layout antigo rdvex-launcher/RdvexLauncher e mantido quando existe.
        var legacy = Path.Combine(dataHome, "rdvex-launcher", "RdvexLauncher");
        return Directory.Exists(legacy) ? Path.Combine(dataHome, "rdvex-launcher") : dataHome;
    }

    private static string LinuxCacheBase()
    {
        var cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        return string.IsNullOrEmpty(cacheHome)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache")
            : cacheHome;
    }
}
