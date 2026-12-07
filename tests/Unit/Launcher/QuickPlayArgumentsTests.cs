using System;
using System.Globalization;
using Xunit;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.UnitTests.Launcher;

public class QuickPlayArgumentsTests
{
    [Theory]
    [InlineData("1.20.1", "host", 25565)]
    [InlineData("1.21", "host", 25565)]
    public void BuildQuickPlayArgs_Multiplayer_ReturnsQuickPlayFormat(string mcVersion, string host, int port)
    {
        // Act
        var args = MainWindowViewModel.BuildQuickPlayArgs(mcVersion, host, port);

        // Assert
        Assert.StartsWith("--quickPlayMultiplayer ", args);
        var parts = args.Split(' ');
        Assert.Equal(2, parts.Length);
        var hostPort = parts[1];
        var hostFromArgs = hostPort.Split(':')[0];
        var portFromArgs = int.Parse(hostPort.Split(':')[1], CultureInfo.InvariantCulture);
        Assert.Equal(host, hostFromArgs);
        Assert.Equal(port, portFromArgs);
    }

    [Theory]
    [InlineData("1.19.4", "host", 25565)]
    [InlineData("1.16.5", "host", 25565)]
    public void BuildQuickPlayArgs_Server_ReturnsServerFormat(string mcVersion, string host, int port)
    {
        // Act
        var args = MainWindowViewModel.BuildQuickPlayArgs(mcVersion, host, port);

        // Assert
        Assert.StartsWith("--server ", args);
        var parts = args.Split(' ');
        Assert.Equal(4, parts.Length);
        var hostFromArgs = parts[1];
        var portPart = parts[3];
        var portFromArgs = int.Parse(portPart, CultureInfo.InvariantCulture);
        Assert.Equal(host, hostFromArgs);
        Assert.Equal(port, portFromArgs);
    }

    [Fact]
    public void BuildQuickPlayArgs_NoQuotes_AreUsed()
    {
        // Act
        var argsMulti = MainWindowViewModel.BuildQuickPlayArgs("1.20.1", "host", 25565);
        var argsServer = MainWindowViewModel.BuildQuickPlayArgs("1.19.4", "host", 25565);

        // Assert
        Assert.DoesNotContain("\"", argsMulti);
        Assert.DoesNotContain("\"", argsServer);
    }

    [Theory]
    [InlineData("1.20.1", true)]
    [InlineData("1.21", true)]
    [InlineData("1.19.4", false)]
    [InlineData("1.16.5", false)]
    [InlineData("", false)]
    public void SupportsQuickPlayMultiplayer_Version_ReturnsExpected(string mcVersion, bool expected)
    {
        // Act
        var result = MainWindowViewModel.SupportsQuickPlayMultiplayer(mcVersion);

        // Assert
        Assert.Equal(expected, result);
    }
}