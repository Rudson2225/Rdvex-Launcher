using FluentAssertions;
using Rdvex.Launcher.Core.Infrastructure.Servers;

namespace Rdvex.Launcher.Core.Tests.Servers;

/// <summary>
/// A mediana e o ponto do ping: uma amostra lenta nao pode virar o numero
/// exibido, e amostra perdida nao pode inventar latencia.
/// </summary>
public sealed class TcpPingerTests
{
    [Fact]
    public async Task Mediana_de_tres_amostras_ignora_extremos()
    {
        var samples = new Queue<int?>(new int?[] { 120, 20, 45 });
        var pinger = new TcpPinger((_, _, _) => Task.FromResult(samples.Dequeue()));

        var result = await pinger.MeasureAsync("example.test", 25565, CancellationToken.None);

        result.Should().Be(45);
    }

    [Fact]
    public async Task Amostra_nula_e_descartada_e_mediana_usa_as_restantes()
    {
        var samples = new Queue<int?>(new int?[] { null, 30, 10 });
        var pinger = new TcpPinger((_, _, _) => Task.FromResult(samples.Dequeue()));

        var result = await pinger.MeasureAsync("example.test", 25565, CancellationToken.None);

        result.Should().Be(20);
    }

    [Fact]
    public async Task Todas_as_amostras_falhando_devolvem_nulo()
    {
        var pinger = new TcpPinger((_, _, _) => Task.FromResult<int?>(null));

        var result = await pinger.MeasureAsync("example.test", 25565, CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task Cancelamento_do_chamador_propaga()
    {
        var pinger = new TcpPinger((_, _, _) => Task.FromResult<int?>(1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => pinger.MeasureAsync("example.test", 25565, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
