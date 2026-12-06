using FluentAssertions;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// O manifest decide jars e hashes; http fora do loopback abre MITM.
/// </summary>
public class ManifestUrlPolicyTests
{
    [Theory]
    [InlineData("https://example.com/pack.json", true)]
    [InlineData("http://localhost:8080/pack.json", true)]
    [InlineData("http://127.0.0.1:8080/pack.json", true)]
    [InlineData("http://[::1]:8080/pack.json", true)]
    [InlineData("http://example.com/pack.json", false)]
    [InlineData("http://192.168.0.10/pack.json", false)]
    [InlineData("ftp://example.com/pack.json", false)]
    public void IsAllowedManifestUrl_exige_https_fora_do_loopback(string url, bool expected)
    {
        MainWindowViewModel.IsAllowedManifestUrl(new Uri(url)).Should().Be(expected);
    }
}
