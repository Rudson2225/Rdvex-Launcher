using FluentAssertions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

public sealed class InstanceVerifierTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Verify_de_instancia_integra_esta_saudavel()
    {
        await InstallTwoFileInstanceAsync();

        var report = await _workspace.Verifier.VerifyAsync(
            "meu-pack",
            cancellationToken: TestToken);

        report.IsHealthy.Should().BeTrue();
        report.Files.Should().HaveCount(2);
        report.CheckedCount.Should().Be(2);
    }

    [Fact]
    public async Task Verify_detecta_faltante_e_conteudo_divergente()
    {
        await InstallTwoFileInstanceAsync();

        File.Delete(_workspace.InstanceFile("meu-pack", ".minecraft/mods/a.jar"));
        // Mesmo tamanho, outro conteudo: so o hash acusa.
        _workspace.WriteInstanceFile("meu-pack", ".minecraft/mods/b.jar", "XXX");

        var report = await _workspace.Verifier.VerifyAsync(
            "meu-pack",
            cancellationToken: TestToken);

        report.IsHealthy.Should().BeFalse();
        report.RepairableCount.Should().Be(2);

        report.Files.Should().Contain(file => file.Path == ".minecraft/mods/a.jar" && file.Verdict == FileVerificationVerdict.Missing);
        report.Files.Should().Contain(file => file.Path == ".minecraft/mods/b.jar" && file.Verdict == FileVerificationVerdict.HashMismatch);
    }

    [Fact]
    public async Task Verify_nao_conta_dado_de_jogador_como_arquivo_inesperado()
    {
        await InstallTwoFileInstanceAsync();

        _workspace.WriteInstanceFile("meu-pack", ".minecraft/saves/mundo/level.dat", "save");
        _workspace.WriteInstanceFile("meu-pack", ".minecraft/logs/latest.log", "log");
        _workspace.WriteInstanceFile("meu-pack", ".minecraft/estranho.txt", "sobrou");
        _workspace.WriteInstanceFile("meu-pack", InstanceLayout.LockFileName, "{}");

        var report = await _workspace.Verifier.VerifyAsync(
            "meu-pack",
            new VerificationOptions { ComputeUnexpectedFiles = true },
            TestToken);

        report.UnexpectedFiles.Should().Equal(".minecraft/estranho.txt");
    }

    [Fact]
    public async Task Verify_publica_evento_com_a_saude_da_instancia()
    {
        await InstallTwoFileInstanceAsync();

        InstanceVerifiedEvent? published = null;
        using var subscription = _workspace.Events.Subscribe(
            notification => published = notification as InstanceVerifiedEvent);

        await _workspace.Verifier.VerifyAsync("meu-pack", cancellationToken: TestToken);

        published.Should().NotBeNull();
        published!.IsHealthy.Should().BeTrue();
        published.CheckedCount.Should().Be(2);
        published.ProblemCount.Should().Be(0);
    }

    private async Task InstallTwoFileInstanceAsync()
    {
        const string urlA = "https://cdn.test/a.jar";
        const string urlB = "https://cdn.test/b.jar";
        _workspace.Serve(urlA, "AAA");
        _workspace.Serve(urlB, "BBB");

        var manifest = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/a.jar", "AAA", urlA),
            TestData.RemoteFile(".minecraft/mods/b.jar", "BBB", urlB));

        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);
    }
}
