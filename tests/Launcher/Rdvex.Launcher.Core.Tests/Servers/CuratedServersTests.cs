using FluentAssertions;
using Rdvex.Launcher.Core.Infrastructure.Servers;

namespace Rdvex.Launcher.Core.Tests.Servers;

/// <summary>A lista curada e a unica fonte de servidores; ela nao pode nascer vazia nem com host invalido.</summary>
public sealed class CuratedServersTests
{
    [Fact]
    public void Lista_tem_pelo_menos_oito_servidores_reais()
    {
        CuratedServers.All.Should().HaveCountGreaterThanOrEqualTo(8);
        CuratedServers.All.Select(server => server.Name).Should().OnlyHaveUniqueItems();
        CuratedServers.All.Select(server => server.Host).Should().OnlyHaveUniqueItems();

        foreach (var server in CuratedServers.All)
        {
            server.Name.Should().NotBeNullOrWhiteSpace();
            server.Host.Should().NotBeNullOrWhiteSpace().And.NotContain(" ");
            Uri.CheckHostName(server.Host).Should()
                .NotBe(UriHostNameType.Unknown, $"{server.Host} deve ser um host valido");

            if (server.Port is not null)
            {
                server.Port.Value.Should().BeInRange(1, 65535);
            }
        }
    }
}
