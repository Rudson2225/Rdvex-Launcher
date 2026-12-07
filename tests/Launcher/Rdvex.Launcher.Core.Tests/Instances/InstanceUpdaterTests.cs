using FluentAssertions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

public sealed class InstanceUpdaterTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Cancelamento_no_meio_do_download_propaga_e_devolve_a_instancia_original()
    {
        const string changedUrl = "https://cdn.test/mods/a.jar";
        const string addedUrl = "https://cdn.test/mods/b.jar";

        _workspace.Serve(changedUrl, "a1");
        var v1 = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/a.jar", "a1", changedUrl));
        await _workspace.Installer.InstallAsync(
            new InstallRequest { Manifest = v1 },
            cancellationToken: TestToken);

        _workspace.Serve(changedUrl, "a2");
        _workspace.Serve(addedUrl, "b2");
        var v2 = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/a.jar", "a2", changedUrl),
            TestData.RemoteFile(".minecraft/mods/b.jar", "b2", addedUrl));

        using var cts = new CancellationTokenSource();
        var errors = new List<LauncherErrorEvent>();
        using var subscription = _workspace.Events.Subscribe(notification =>
        {
            if (notification is LauncherErrorEvent error)
            {
                errors.Add(error);
            }

            if (notification is UpdateProgressEvent { Stage: OperationStage.Downloading, FilesCompleted: 1 })
            {
                cts.Cancel();
            }
        });

        var act = () => _workspace.Updater.UpdateAsync("meu-pack", v2, cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        errors.Should().BeEmpty();
        _workspace.ReadInstanceFile("meu-pack", ".minecraft/mods/a.jar").Should().Be("a1");
        _workspace.InstanceFileExists("meu-pack", ".minecraft/mods/b.jar").Should().BeFalse();
        Directory
            .Exists(Path.Combine(_workspace.Paths.GetInstanceDirectory("meu-pack"), ".rn", "staging-update"))
            .Should().BeFalse();
    }
}
