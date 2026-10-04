using FluentAssertions;
using RedeNerd.Launcher.Core.Abstractions.Accounts;
using RedeNerd.Launcher.Core.Application.Accounts;
using RedeNerd.Launcher.Core.Domain.Accounts;
using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Core.Tests.Accounts;

public sealed class OfflineProfileTests
{
    [Theory]
    [InlineData("Steve")]
    [InlineData("a_b9")]
    [InlineData("ABC123xyz_42")]
    public void Nome_valido_passa_na_regra(string playerName) =>
        PlayerNameRules.IsValid(playerName).Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("12345678901234567")]
    [InlineData("com espaco")]
    [InlineData("acentuação")]
    public void Nome_invalido_e_recusado_com_motivo(string? playerName)
    {
        PlayerNameRules.IsValid(playerName).Should().BeFalse();
        PlayerNameRules.TryValidate(playerName, out var reason).Should().BeFalse();
        reason.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Id_offline_e_deterministico_e_no_formato_de_uuid()
    {
        var first = OfflinePlayerId.Create("Steve");
        var second = OfflinePlayerId.Create("Steve");
        var other = OfflinePlayerId.Create("Alex");

        first.Should().Be(second);
        first.Should().NotBe(other);
        first.Should().MatchRegex("^[0-9a-f]{8}-[0-9a-f]{4}-3[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$");
    }

    [Fact]
    public void Perfil_offline_nunca_finge_que_e_conta_microsoft()
    {
        var profile = new OfflineProfileFactory().Create("Steve");

        profile.Kind.Should().Be(AccountKind.Offline);
        profile.IsOffline.Should().BeTrue();
        profile.DisplayName.Should().Be("Steve");
        profile.Id.Should().StartWith("offline-");
        profile.Uuid.Should().Be(OfflinePlayerId.Create("Steve"));
        profile.CreatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Criar_perfil_com_nome_invalido_e_erro_tipado_de_validacao()
    {
        var factory = new OfflineProfileFactory();

        var act = () => factory.Create("x");

        act.Should().Throw<LauncherException>()
            .Where(exception => exception.Code == LauncherErrorCode.ValidationError);
    }
}
