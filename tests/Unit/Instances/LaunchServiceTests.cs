using RedeNerd.Application.Abstractions;
using RedeNerd.Application.Instances;
using RedeNerd.Domain.Instances;
using RedeNerd.Infrastructure.InstanceManagerImpl;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

public sealed class LaunchServiceTests
{
    private static readonly string[] FakeClasspath =
    [
        "/fake/path/library.jar",
    ];

    private readonly IProcessExecutor _processExecutor;
    private readonly IJavaRuntimeResolver _javaResolver;
    private readonly IFileSystem _fileSystem;
    private readonly LaunchService _launchService;

    public LaunchServiceTests()
    {
        _processExecutor = Substitute.For<IProcessExecutor>();
        _javaResolver = Substitute.For<IJavaRuntimeResolver>();
        _fileSystem = Substitute.For<IFileSystem>();
        _launchService = new LaunchService(_processExecutor, _javaResolver, _fileSystem, NullLogger<LaunchService>.Instance);
    }

    [Fact]
    public async Task LaunchAsync_returns_error_when_instance_already_running()
    {
        var ct = TestContext.Current.CancellationToken;
        var instanceId = "test-instance";
        var instanceDir = Path.Combine(Path.GetTempPath(), $"RedeNerd-test-{Guid.NewGuid()}");

        try
        {
            Directory.CreateDirectory(instanceDir);
            Directory.CreateDirectory(Path.Combine(instanceDir, "libraries"));
            Directory.CreateDirectory(Path.Combine(instanceDir, "versions"));

            var context = new InstanceLaunchContext
            {
                InstanceId = instanceId,
                JavaExecutablePath = "/usr/bin/java",
                InstanceDirectory = instanceDir,
            };

            var mockHandle = Substitute.For<IProcessHandle>();
            mockHandle.ProcessId.Returns(12345L);
            mockHandle.HasExited.Returns(false);

            _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
            _fileSystem.FileExists(context.JavaExecutablePath).Returns(true);
            _fileSystem.EnumerateFiles(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
                .Returns(FakeClasspath);

            _processExecutor.StartAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(),
                Arg.Any<IReadOnlyDictionary<string, string>>(),
                Arg.Any<CancellationToken>())
                .Returns(mockHandle);

            var firstResult = await _launchService.LaunchAsync(context, ct);
            Assert.True(firstResult.Success);

            var secondResult = await _launchService.LaunchAsync(context, ct);
            Assert.False(secondResult.Success);
            Assert.Equal(LaunchErrorCode.AlreadyRunning, secondResult.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(instanceDir))
            {
                Directory.Delete(instanceDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LaunchAsync_returns_error_when_instance_directory_does_not_exist()
    {
        var ct = TestContext.Current.CancellationToken;
        var context = new InstanceLaunchContext
        {
            InstanceId = "nonexistent-instance",
            JavaExecutablePath = "/usr/bin/java",
            InstanceDirectory = "/nonexistent/path",
        };

        _fileSystem.DirectoryExists(context.InstanceDirectory).Returns(false);

        var result = await _launchService.LaunchAsync(context, ct);

        Assert.False(result.Success);
        Assert.Equal(LaunchErrorCode.InstanceNotFound, result.ErrorCode);
    }

    [Fact]
    public async Task StopAsync_returns_false_when_instance_not_running()
    {
        var ct = TestContext.Current.CancellationToken;
        var result = await _launchService.StopAsync("not-running-instance", ct);

        Assert.False(result);
    }

    [Fact]
    public async Task GetStatusAsync_returns_ready_when_instance_not_running()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(
            InstanceStatus.Ready,
            await _launchService.GetStatusAsync("not-running-instance", ct));
    }
}
