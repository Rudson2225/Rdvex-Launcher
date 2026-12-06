using FluentAssertions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

public sealed class InstanceInstallerTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    /// <summary>xUnit quer o token do contexto em todo metodo que aceita um.</summary>
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Install_escreve_os_arquivos_e_o_manifest_e_nao_deixa_staging_para_tras()
    {
        const string content = "conteudo de um mod";
        const string url = "https://cdn.test/mods/cool.jar";
        _workspace.Serve(url, content);

        var manifest = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/cool.jar", content, url));

        var stored = await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        stored.ContentHash.Should().NotBeNullOrEmpty();
        _workspace.ReadInstanceFile("meu-pack", ".minecraft/mods/cool.jar").Should().Be(content);
        _workspace.FileSystem
            .FileExists(Path.Combine(_workspace.Paths.GetInstanceDirectory("meu-pack"), "instance.json"))
            .Should().BeTrue();

        // Staging fica fora da instancia; depois do commit ele tem que sumir.
        Directory
            .Exists(Path.Combine(_workspace.Paths.InstancesDirectory, ".staging", "meu-pack"))
            .Should().BeFalse();

        var report = await _workspace.Verifier.VerifyAsync("meu-pack", cancellationToken: TestToken);
        report.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task Install_recusa_instancia_existente_e_nao_mexe_no_que_esta_la()
    {
        const string url = "https://cdn.test/mods/cool.jar";
        _workspace.Serve(url, "v1");
        var original = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "v1", url));

        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = original },
            cancellationToken: TestToken);

        var act = () => _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = original },
            cancellationToken: TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.InvalidState);

        _workspace.ReadInstanceFile("meu-pack", ".minecraft/mods/cool.jar").Should().Be("v1");
        var stored = await _workspace.Store.FindAsync("meu-pack", TestToken);
        stored.Should().NotBeNull();
        stored!.ContentHash.Should().Be(_workspace.Manifests.WithContentHash(original).ContentHash);
    }

    [Fact]
    public async Task Install_com_falha_de_download_nao_deixa_nem_a_metade_da_instancia()
    {
        const string url = "https://cdn.test/mods/cool.jar";
        _workspace.Serve(url, "conteudo");
        _workspace.Downloads.FailingUrls.Add(url);

        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "conteudo", url));
        var act = () => _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.NetworkError);

        Directory.Exists(_workspace.Paths.GetInstanceDirectory("meu-pack")).Should().BeFalse();
        Directory
            .Exists(Path.Combine(_workspace.Paths.InstancesDirectory, ".staging", "meu-pack"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Install_sobrescrevendo_com_falha_devolve_a_instancia_original_intacta()
    {
        const string originalUrl = "https://cdn.test/mods/cool.jar";
        const string brokenUrl = "https://cdn.test/mods/other.jar";
        _workspace.Serve(originalUrl, "v1");
        _workspace.Serve(brokenUrl, "v2");

        var v1 = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "v1", originalUrl));
        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = v1 },
            cancellationToken: TestToken);
        var v1Hash = _workspace.Manifests.WithContentHash(v1).ContentHash;

        _workspace.Downloads.FailingUrls.Add(brokenUrl);
        var v2 = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "v2", brokenUrl));
        var act = () => _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = v2, OverwriteExisting = true },
            cancellationToken: TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.NetworkError);

        _workspace.ReadInstanceFile("meu-pack", ".minecraft/mods/cool.jar").Should().Be("v1");
        var stored = await _workspace.Store.FindAsync("meu-pack", TestToken);
        stored.Should().NotBeNull();
        stored!.ContentHash.Should().Be(v1Hash);
    }

    [Fact]
    public async Task Install_com_caminho_protegido_falha_antes_de_qualquer_escrita()
    {
        const string url = "https://cdn.test/nao-deveria-baixar.jar";
        _workspace.Serve(url, "conteudo");

        var manifest = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/saves/world/mundo.dat", "conteudo", url));

        var act = () => _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.ManifestInvalid);

        _workspace.Downloads.RequestedUrls.Should().BeEmpty();
        Directory.Exists(_workspace.Paths.GetInstanceDirectory("meu-pack")).Should().BeFalse();
    }

    [Fact]
    public async Task Cancelamento_no_meio_do_download_propaga_e_limpa_o_staging_sem_evento_de_erro()
    {
        const string firstUrl = "https://cdn.test/mods/a.jar";
        const string secondUrl = "https://cdn.test/mods/b.jar";
        _workspace.Serve(firstUrl, "a");
        _workspace.Serve(secondUrl, "b");

        var manifest = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/a.jar", "a", firstUrl),
            TestData.RemoteFile(".minecraft/mods/b.jar", "b", secondUrl));

        using var cts = new CancellationTokenSource();
        var errors = new List<LauncherErrorEvent>();
        using var subscription = _workspace.Events.Subscribe(notification =>
        {
            if (notification is LauncherErrorEvent error)
            {
                errors.Add(error);
            }

            if (notification is InstallProgressEvent { Stage: OperationStage.Downloading, FilesCompleted: 1 })
            {
                cts.Cancel();
            }
        });

        var act = () => _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        errors.Should().BeEmpty();
        Directory.Exists(_workspace.Paths.GetInstanceDirectory("meu-pack")).Should().BeFalse();
        Directory
            .Exists(Path.Combine(_workspace.Paths.InstancesDirectory, ".staging", "meu-pack"))
            .Should().BeFalse();
    }
}
