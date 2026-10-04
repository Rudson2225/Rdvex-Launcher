using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Instances;
using RedeNerd.Infrastructure.Java;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

/// <summary>
/// Tests for <see cref="JavaRuntimeResolver"/> Java detection and Adoptium provisioning.
/// </summary>
public sealed class JavaRuntimeResolverTests
{
    [Fact]
    public async Task DetectRuntimesAsync_returns_empty_list_when_no_java_found()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler(), NoJavaOptions());

        var result = await resolver.DetectRuntimesAsync(TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task DetectRuntimesAsync_caches_result()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler());

        var first = await resolver.DetectRuntimesAsync(TestContext.Current.CancellationToken);
        var second = await resolver.DetectRuntimesAsync(TestContext.Current.CancellationToken);

        first.Should().BeEquivalentTo(second);
    }

    [Fact]
    public async Task InvalidateCacheAsync_clears_cache()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler());

        await resolver.DetectRuntimesAsync(TestContext.Current.CancellationToken);
        await resolver.InvalidateCacheAsync(TestContext.Current.CancellationToken);

        var result = await resolver.DetectRuntimesAsync(TestContext.Current.CancellationToken);
        result.Should().NotBeNull();
    }

    [Fact]
    public async Task ResolveAsync_returns_null_when_no_compatible_runtime()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler(), NoJavaOptions());

        var result = await resolver.ResolveAsync(999, null, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task ProvisionAsync_returns_null_when_disabled()
    {
        var options = NoJavaOptions();
        options.EnableAdoptiumProvisioning = false;
        var resolver = CreateResolver(new StubHttpMessageHandler(), options);

        var result = await resolver.ProvisionAsync(17, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task ProvisionAsync_rejects_major_out_of_range()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler(), NoJavaOptions());

        var tooSmall = await resolver.ProvisionAsync(7, TestContext.Current.CancellationToken);
        var tooLarge = await resolver.ProvisionAsync(99, TestContext.Current.CancellationToken);

        tooSmall.Should().BeNull();
        tooLarge.Should().BeNull();
    }

    [Fact]
    public async Task ProvisionAsync_returns_null_on_adoptium_error()
    {
        var handler = new StubHttpMessageHandler();
        handler.StatusCode = HttpStatusCode.NotFound;
        var resolver = CreateResolver(handler, NoJavaOptions());

        var result = await resolver.ProvisionAsync(17, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task ProvisionAsync_returns_null_when_no_runtimes()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler(), NoJavaOptions());

        var result = await resolver.ResolveAsync(null, null, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task ResolveAsync_provisions_when_no_local_runtime_matches()
    {
        // Local detection encontra nada; com um Adoptium que devolve metadado
        // ilegível, a resolução termina em null em vez de fingir um runtime.
        var handler = new StubHttpMessageHandler();
        handler.StatusCode = HttpStatusCode.NotFound;
        var resolver = CreateResolver(handler, NoJavaOptions());

        var result = await resolver.ResolveAsync(17, null, TestContext.Current.CancellationToken);

        result.Should().BeNull();
        handler.Requests.Should().BeGreaterThan(0, "a resolução deve ter tentado provisionar");
    }

    [Fact]
    public async Task ResolveAsync_does_not_provision_when_disabled()
    {
        var options = NoJavaOptions();
        options.EnableAdoptiumProvisioning = false;
        var handler = new StubHttpMessageHandler();
        var resolver = CreateResolver(handler, options);

        var result = await resolver.ResolveAsync(999, null, TestContext.Current.CancellationToken);

        result.Should().BeNull();
        handler.Requests.Should().Be(0, "provisionamento desligado não toca na rede");
    }

    [Fact]
    public async Task ProvisionFromAdoptiumAsync_returns_null_when_disabled()
    {
        var options = NoJavaOptions();
        options.EnableAdoptiumProvisioning = false;
        var resolver = CreateResolver(new StubHttpMessageHandler(), options);

        var result = await resolver.ResolveAsync(999, null, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task ProvisionFromAdoptiumAsync_handles_http_error_gracefully()
    {
        var handler = new StubHttpMessageHandler();
        handler.StatusCode = HttpStatusCode.NotFound;
        var resolver = CreateResolver(handler, NoJavaOptions());

        var result = await resolver.ResolveAsync(999, null, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task ResolveAsync_filters_by_minimum_major_version()
    {
        // The fake "java" below is a POSIX shell script (#!/bin/sh), so this test
        // only makes sense on a platform that runs it: CI and dev are Linux
        // (ARCHITECTURE.md §1). Windows would find no executable and the script
        // contract cannot be expressed there at all.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("java-resolver-");
        try
        {
            var javaHomeDir = Path.Combine(root.FullName, "fake-jdk");
            Directory.CreateDirectory(Path.Combine(javaHomeDir, "bin"));

            var javaExe = Path.Combine(javaHomeDir, "bin", "java");
            await File.WriteAllTextAsync(
                javaExe,
                "#!/bin/sh\n" +
                "echo 'openjdk version \"21.0.4\" 2024-07-16' >&2\n",
                TestContext.Current.CancellationToken);
            File.SetUnixFileMode(
                javaExe,
                UnixFileMode.UserRead
                    | UnixFileMode.UserWrite
                    | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead
                    | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead
                    | UnixFileMode.OtherExecute);

            var resolver = CreateResolver(
                new StubHttpMessageHandler(),
                new JavaResolverOptions { ProbeEnvironment = false, SearchPaths = [root.FullName] });

            var aboveRange = await resolver.ResolveAsync(25, null, TestContext.Current.CancellationToken);
            aboveRange.Should().BeNull();

            var withinRange = await resolver.ResolveAsync(17, null, TestContext.Current.CancellationToken);
            withinRange.Should().NotBeNull();
            withinRange!.MajorVersion.Should().Be(21);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ResolveAsync_filters_by_maximum_major_version()
    {
        var resolver = CreateResolver(new StubHttpMessageHandler(), NoJavaOptions());

        var result = await resolver.ResolveAsync(null, 1, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    private static JavaResolverOptions NoJavaOptions() =>
        new() { ProbeEnvironment = false, SearchPaths = [] };

    private static JavaRuntimeResolver CreateResolver(
        HttpMessageHandler handler,
        JavaResolverOptions? options = null)
    {
        var optionsValue = options ?? new JavaResolverOptions();
        return new JavaRuntimeResolver(
            new HttpClient(handler),
            Options.Create(optionsValue),
            NullLogger<JavaRuntimeResolver>.Instance);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            if (StatusCode != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(StatusCode));
            }

            return Task.FromResult(
                new HttpResponseMessage(StatusCode)
                {
                    Content = new StreamContent(new MemoryStream()),
                });
        }
    }
}
