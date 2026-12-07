using FluentAssertions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

public sealed class InstanceLaunchContextTests
{
    [Theory]
    [InlineData(0, null, null)]
    [InlineData(null, -1, null)]
    [InlineData(null, null, 0)]
    public void Memoria_nao_positiva_e_recusada(int? memoryMb, int? minimumMb, int? maximumMb)
    {
        var context = Context(memoryMb, minimumMb, maximumMb);

        var act = context.Validate;

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Min_maior_que_Max_e_recusado_com_os_dois_valores_na_mensagem()
    {
        var context = Context(null, 4096, 1024);

        var act = context.Validate;

        act.Should().Throw<ArgumentException>()
            .WithMessage("*4096*1024*");
    }

    [Fact]
    public void Memoria_configurada_dentro_da_regra_passa()
    {
        var context = Context(2048, 1024, 4096);

        context.Validate();
    }

    private static InstanceLaunchContext Context(int? memoryMb, int? minimumMb, int? maximumMb) =>
        new()
        {
            InstanceId = "alpha",
            InstanceName = "Instancia de teste",
            Manifest = TestData.Manifest("alpha"),
            MemoryMb = memoryMb,
            MinimumMemoryMb = minimumMb,
            MaximumMemoryMb = maximumMb,
        };
}
