using System.Text;
using RedeNerd.Application.Abstractions;
using RedeNerd.Application.DownloadEngine;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Instances;
using RedeNerd.Domain.Modpacks;
using RedeNerd.Infrastructure.InstanceManagerImpl;
using NSubstitute;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

public sealed class ModManagerTests
{
    private readonly IFileSystem _fileSystem;
    private readonly IHashService _hashService;
    private readonly IDownloadManager _downloadManager;
    private readonly ModManager _modManager;

    public ModManagerTests()
    {
        _fileSystem = Substitute.For<IFileSystem>();

        // The data root every instance path is built from. ModManager captures it at
        // construction, so it has to be set before the subject is created.
        _fileSystem.BasePath.Returns("/data");
        _hashService = Substitute.For<IHashService>();
        _downloadManager = Substitute.For<IDownloadManager>();
        _modManager = new ModManager(_fileSystem, _hashService, _downloadManager);
    }

    [Fact]
    public async Task ListModsAsync_returns_empty_list_when_mods_directory_does_not_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(false);

        var mods = await _modManager.ListModsAsync("test-instance", ct);

        Assert.Empty(mods);
    }

    [Fact]
    public async Task RemoveModAsync_returns_false_when_mods_directory_does_not_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(false);

        var result = await _modManager.RemoveModAsync("test-instance", "test-mod", ct);

        Assert.False(result);
    }

    [Fact]
    public async Task EnableModAsync_throws_when_mods_directory_does_not_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(false);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _modManager.EnableModAsync("test-instance", "test-mod", ct));
    }

    [Fact]
    public async Task DisableModAsync_throws_when_mods_directory_does_not_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(false);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _modManager.DisableModAsync("test-instance", "test-mod", ct));
    }

    [Fact]
    public async Task ListModsAsync_reports_a_disabled_mod_under_the_id_every_operation_uses()
    {
        var ct = TestContext.Current.CancellationToken;
        ArrangeModsDirectory("/data/instances/test-instance/.minecraft/mods/sodium.jar.disabled");

        var mods = await _modManager.ListModsAsync("test-instance", ct);

        var mod = Assert.Single(mods);
        Assert.Equal("sodium", mod.Id);
        Assert.False(mod.IsEnabled);
        Assert.Equal("mods/sodium.jar.disabled", mod.FilePath);
    }

    [Fact]
    public async Task RemoveModAsync_finds_a_disabled_mod_too()
    {
        var ct = TestContext.Current.CancellationToken;
        const string disabled = "/data/instances/test-instance/.minecraft/mods/sodium.jar.disabled";
        ArrangeModsDirectory(disabled);

        var removed = await _modManager.RemoveModAsync("test-instance", "sodium", ct);

        Assert.True(removed);
        _fileSystem.Received(1).DeleteFile(disabled);
    }

    [Fact]
    public async Task EnableModAsync_answers_to_the_id_that_DisableModAsync_produces()
    {
        var ct = TestContext.Current.CancellationToken;
        const string disabled = "/data/instances/test-instance/.minecraft/mods/sodium.jar.disabled";
        ArrangeModsDirectory(disabled);

        var enabled = await _modManager.EnableModAsync("test-instance", "sodium", ct);

        Assert.True(enabled.IsEnabled);
        Assert.Equal("mods/sodium.jar", enabled.FilePath);
        _fileSystem.Received(1).MoveFile(disabled, "/data/instances/test-instance/.minecraft/mods/sodium.jar", overwrite: true);
    }

    [Fact]
    public async Task InstallModAsync_sends_one_file_to_the_game_directory_through_the_download_engine()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        _fileSystem.GetFileLength(Arg.Any<string>()).Returns(4096);
        _fileSystem.OpenRead(Arg.Any<string>()).Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes("jar")));
        _hashService.ComputeSha512Async(Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns("aabbcc");

        DownloadPlan? capturedPlan = null;
        string? capturedRoot = null;
        _downloadManager.DownloadAsync(
                Arg.Do<DownloadPlan>(plan => capturedPlan = plan),
                Arg.Do<string>(root => capturedRoot = root),
                Arg.Any<IProgress<DownloadProgress>?>(),
                Arg.Any<CancellationToken>())
            .Returns(true);

        var modInfo = new ModInfo
        {
            Id = "test-mod",
            Name = "Test Mod",
            FilePath = "mods/test-mod.jar",
        };

        var installed = await _modManager.InstallModAsync(
            "test-instance",
            modInfo,
            "https://example.com/mod.jar",
            ct);

        Assert.NotNull(capturedPlan);
        var item = Assert.Single(capturedPlan.Items);
        Assert.Equal("mods/test-mod.jar", item.Path);
        Assert.Equal("https://example.com/mod.jar", item.Url);

        // The engine writes relative to the game directory, which is where Minecraft looks.
        Assert.Equal(Path.Combine("/data", "instances", "test-instance", ".minecraft"), capturedRoot);

        Assert.True(installed.IsEnabled);
        Assert.Equal("mods/test-mod.jar", installed.FilePath);
        Assert.Equal(4096, installed.FileSize);
        Assert.Equal("aabbcc", installed.Sha512);
    }

    [Fact]
    public async Task InstallModAsync_reports_a_failed_download_as_a_failure_instead_of_a_silent_success()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
        _downloadManager.DownloadAsync(
                Arg.Any<DownloadPlan>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<DownloadProgress>?>(),
                Arg.Any<CancellationToken>())
            .Returns(false);

        var modInfo = new ModInfo
        {
            Id = "test-mod",
            Name = "Test Mod",
            FilePath = "mods/test-mod.jar",
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _modManager.InstallModAsync("test-instance", modInfo, "https://example.com/mod.jar", ct));
    }

    [Fact]
    public async Task InstallModAsync_refuses_to_work_on_an_instance_that_does_not_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(false);

        var modInfo = new ModInfo
        {
            Id = "test-mod",
            Name = "Test Mod",
            FilePath = "mods/test-mod.jar",
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _modManager.InstallModAsync("test-instance", modInfo, "https://example.com/mod.jar", ct));

        await _downloadManager.DidNotReceive().DownloadAsync(
            Arg.Any<DownloadPlan>(), Arg.Any<string>(), Arg.Any<IProgress<DownloadProgress>?>(), Arg.Any<CancellationToken>());
    }

    private void ArrangeModsDirectory(params string[] files)
    {
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
        _fileSystem.EnumerateFiles(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(_ => files.ToList());
        _fileSystem.GetFileLength(Arg.Any<string>()).Returns(1024);
        _fileSystem.OpenRead(Arg.Any<string>()).Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes("jar")));
        _hashService.ComputeSha512Async(Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns("deadbeef");
    }
}
