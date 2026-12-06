using FluentAssertions;
using Rdvex.Launcher.Desktop.Cli;

namespace Rdvex.UnitTests.Cli;

public sealed class CliCommandParserTests
{
    [Fact]
    public void Sem_argumentos_abre_a_interface()
    {
        CliCommandParser.TryParse([], out var command, out var error).Should().BeTrue();

        command.Kind.Should().Be(CliCommandKind.Ui);
        command.Argument.Should().BeNull();
        error.Should().BeNull();
    }

    [Theory]
    [InlineData("--help", CliCommandKind.Help, null)]
    [InlineData("-h", CliCommandKind.Help, null)]
    [InlineData("--version", CliCommandKind.Version, null)]
    [InlineData("--check-java", CliCommandKind.CheckJava, null)]
    [InlineData("--list-instances", CliCommandKind.ListInstances, null)]
    [InlineData("--install", CliCommandKind.Install, "pacote.mrpack")]
    [InlineData("--install", CliCommandKind.Install, "https://exemplo.invalid/manifest.json")]
    [InlineData("--launch", CliCommandKind.Launch, "minha-instancia")]
    internal void Comandos_reconhecidos_viram_a_acao_certa(string option, CliCommandKind kind, string? argument)
    {
        var args = argument is null ? new[] { option } : new[] { option, argument };

        CliCommandParser.TryParse(args, out var command, out var error).Should().BeTrue();

        command.Kind.Should().Be(kind);
        command.Argument.Should().Be(argument);
        error.Should().BeNull();
    }

    [Theory]
    [InlineData("--install")]
    [InlineData("--launch")]
    public void Argumento_obrigatorio_faltando_falha(string option)
    {
        CliCommandParser.TryParse([option], out _, out var error).Should().BeFalse();

        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("--desconhecido")]
    [InlineData("listar")]
    [InlineData("-x")]
    public void Comando_desconhecido_falha(string option)
    {
        CliCommandParser.TryParse([option], out _, out var error).Should().BeFalse();

        error.Should().Contain(option);
    }

    [Theory]
    [InlineData("--check-java")]
    [InlineData("--list-instances")]
    [InlineData("--help")]
    public void Argumento_extra_falha(string option)
    {
        CliCommandParser.TryParse([option, "extra"], out _, out var error).Should().BeFalse();

        error.Should().Contain("inesperado");
    }

    [Theory]
    [InlineData("--install")]
    [InlineData("--launch")]
    public void Comando_com_valor_recusa_segundo_argumento(string option)
    {
        CliCommandParser.TryParse([option, "a", "b"], out _, out var error).Should().BeFalse();

        error.Should().Contain("inesperado");
    }
}
