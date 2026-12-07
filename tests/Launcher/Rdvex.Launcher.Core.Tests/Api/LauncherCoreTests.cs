using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;
using Rdvex.Launcher.Core.Infrastructure.Paths;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Api;

public sealed class LauncherCoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rdvex-core-facade-").FullName;

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Adapter_ausente_vira_PlatformUnsupported_nunca_lista_vazia()
    {
        using var core = CreateCore(downloads: null);

        var java = () => core.ResolveJavaAsync(new JavaRequirement { MinimumMajor = 17 }, TestToken);
        var contas = () => core.GetProfilesAsync(TestToken);
        var backend = () => core.FetchManifestAsync("pack", "1.0.0", TestToken);

        (await java.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.PlatformUnsupported);
        (await contas.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.PlatformUnsupported);
        (await backend.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.PlatformUnsupported);
    }

    [Fact]
    public async Task Core_instala_e_lista_instancia_com_os_adapters_de_teste()
    {
        var fileSystem = new SystemFileSystem();
        var downloads = new FakeDownloadManager(fileSystem);
        const string url = "https://cdn.test/mods/cool.jar";
        downloads.Files[url] = "conteudo";

        using var core = CreateCore(downloads);

        (await core.ListInstancesAsync(TestToken)).Should().BeEmpty();

        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "conteudo", url));
        var stored = await core.InstallAsync(
            new InstallRequest { Manifest = manifest },
            cancellationToken: TestToken);

        stored.InstanceId.Should().Be("meu-pack");

        var instances = await core.ListInstancesAsync(TestToken);
        instances.Should().ContainSingle();
        instances[0].InstanceName.Should().Be("Instancia de teste");

        core.Api.Should().BeNull();
        core.Paths.RootDirectory.Should().Be(_root);
    }

    [Fact]
    public void Core_sem_plataforma_e_sem_caminhos_prontos_e_erro_tipado()
    {
        var act = () => new LauncherCore(new LauncherCoreOptions());

        act.Should().Throw<LauncherException>()
            .Where(exception => exception.Code == LauncherErrorCode.PlatformUnsupported);
    }

    [Fact]
    public async Task Core_duplica_renomeia_e_exclui_instancia()
    {
        var fileSystem = new SystemFileSystem();
        var downloads = new FakeDownloadManager(fileSystem);
        const string url = "https://cdn.test/mods/cool.jar";
        downloads.Files[url] = "conteudo";

        using var core = CreateCore(downloads);

        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/cool.jar", "conteudo", url));
        await core.InstallAsync(new InstallRequest { Manifest = manifest }, cancellationToken: TestToken);

        var copy = await core.DuplicateInstanceAsync("meu-pack", "Meu Pack 2", TestToken);
        copy.InstanceId.Should().Be("meu-pack-2");
        copy.InstanceName.Should().Be("Meu Pack 2");

        var renamed = await core.RenameInstanceAsync(copy.InstanceId, "Outro Nome", TestToken);
        renamed.InstanceId.Should().Be(copy.InstanceId);
        renamed.InstanceName.Should().Be("Outro Nome");

        await core.DeleteInstanceAsync(copy.InstanceId, TestToken);

        var remaining = await core.ListInstancesAsync(TestToken);
        remaining.Should().ContainSingle();
        remaining[0].InstanceId.Should().Be("meu-pack");
    }

    private LauncherCore CreateCore(IDownloadManager? downloads) =>
        new(
            new LauncherCoreOptions
            {
                PathProvider = new DefaultPathProvider(new StubPlatform(_root), _root),
                FileSystem = new SystemFileSystem(),
                Downloads = downloads,
            });
}
