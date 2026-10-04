using FluentAssertions;
using RedeNerd.Launcher.Core.Application.Instances;
using RedeNerd.Launcher.Core.Domain.Events;
using RedeNerd.Launcher.Core.Tests.Support;

namespace RedeNerd.Launcher.Core.Tests.Instances;

public sealed class InstanceRepairerTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Repair_conserta_arquivo_corrompido_e_o_relatorio_final_fica_saudavel()
    {
        const string url = "https://cdn.test/mods/cool.jar";
        const string content = "conteudo integro";
        _workspace.Serve(url, content);

        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", content, url));
        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        _workspace.WriteInstanceFile("meu-pack", ".minecraft/mods/cool.jar", "lixo no lugar certo");

        var result = await _workspace.Repairer.RepairAsync("meu-pack", cancellationToken: TestToken);

        result.RepairedFileCount.Should().Be(1);
        result.UnrepairablePaths.Should().BeEmpty();
        _workspace.ReadInstanceFile("meu-pack", ".minecraft/mods/cool.jar").Should().Be(content);
        result.FinalReport.Should().NotBeNull();
        result.FinalReport!.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task Repair_reconstroi_arquivo_apagado()
    {
        const string url = "https://cdn.test/mods/cool.jar";
        _workspace.Serve(url, "conteudo");
        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "conteudo", url));
        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        File.Delete(_workspace.InstanceFile("meu-pack", ".minecraft/mods/cool.jar"));

        var result = await _workspace.Repairer.RepairAsync("meu-pack", cancellationToken: TestToken);

        result.RepairedFileCount.Should().Be(1);
        _workspace.InstanceFileExists("meu-pack", ".minecraft/mods/cool.jar").Should().BeTrue();
    }

    [Fact]
    public async Task Repair_de_arquivo_sem_origem_remota_so_relata_o_que_falta()
    {
        var manifest = TestData.Manifest(
            "meu-pack",
            TestData.LocalFile(".minecraft/config/meu.txt", "feito pelo usuario", isRequired: false));

        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);
        _workspace.Downloads.RequestedUrls.Clear();

        _workspace.WriteInstanceFile("meu-pack", ".minecraft/config/meu.txt", "estragado");

        var result = await _workspace.Repairer.RepairAsync("meu-pack", cancellationToken: TestToken);

        result.RepairedFileCount.Should().Be(0);
        result.UnrepairablePaths.Should().ContainSingle().Which.Should().Be(".minecraft/config/meu.txt");
        _workspace.Downloads.RequestedUrls.Should().BeEmpty();
        result.FinalReport!.IsHealthy.Should().BeFalse();

        // Reparo nao pode "consertar" dado do usuario escrevendo por cima.
        _workspace.ReadInstanceFile("meu-pack", ".minecraft/config/meu.txt").Should().Be("estragado");
    }

    [Fact]
    public async Task Repair_de_instancia_saudavel_nao_baixa_nada()
    {
        const string url = "https://cdn.test/mods/cool.jar";
        _workspace.Serve(url, "conteudo");
        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "conteudo", url));
        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);
        _workspace.Downloads.RequestedUrls.Clear();

        var result = await _workspace.Repairer.RepairAsync("meu-pack", cancellationToken: TestToken);

        result.Changed.Should().BeFalse();
        result.RepairedFileCount.Should().Be(0);
        _workspace.Downloads.RequestedUrls.Should().BeEmpty();
        result.FinalReport!.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task Repair_publica_o_evento_com_a_quantidade_consertada()
    {
        const string url = "https://cdn.test/mods/cool.jar";
        _workspace.Serve(url, "conteudo");
        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "conteudo", url));
        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        InstanceRepairedEvent? published = null;
        using var subscription = _workspace.Events.Subscribe(
            notification => published = notification as InstanceRepairedEvent);

        _workspace.WriteInstanceFile("meu-pack", ".minecraft/mods/cool.jar", "lixo");
        await _workspace.Repairer.RepairAsync("meu-pack", cancellationToken: TestToken);

        published.Should().NotBeNull();
        published!.RepairedFileCount.Should().Be(1);
        published.InstanceId.Should().Be("meu-pack");
    }
}
