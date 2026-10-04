using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// The composition root, exercised against a real host.
///
/// These are the checks no unit test can make: a missing service registration, a
/// bad options binding or a middleware ordering mistake only shows up when the
/// container is actually built and a request actually travels through the pipeline.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class HealthEndpointTests(AuthApiFixture fixture) : IAsyncLifetime
{
    private HttpClient Client => fixture.Client;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Health_returns_ok()
    {
        using var response = await Client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Ready_responds()
    {
        using var response = await Client.GetAsync("/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed record VersionResponse(string Name, string? Version, DateTimeOffset Utc);

    [Fact]
    public async Task Version_reports_application_identity()
    {
        var payload = await Client.GetFromJsonAsync<VersionResponse>(
            "/api/version",
            TestContext.Current.CancellationToken);

        Assert.NotNull(payload);
        Assert.Equal("RedeNerd API", payload!.Name);
    }

    [Fact]
    public async Task Every_response_carries_a_correlation_id()
    {
        using var response = await Client.GetAsync("/api/version", TestContext.Current.CancellationToken);

        Assert.True(response.Headers.Contains("X-Correlation-Id"));
    }

    [Fact]
    public async Task Supplied_correlation_id_is_preserved()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/version");
        request.Headers.Add("X-Correlation-Id", "test-correlation-1234");

        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(
            "test-correlation-1234",
            response.Headers.GetValues("X-Correlation-Id").Single());
    }

    [Theory]
    [InlineData("has spaces and <script>")]
    [InlineData("../../etc/passwd")]
    public async Task Hostile_correlation_id_is_replaced_not_echoed(string hostile)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/version");
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", hostile);

        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);

        var value = response.Headers.GetValues("X-Correlation-Id").Single();

        // A client-controlled value that is not a well-formed id is replaced, so it
        // cannot poison every log line for the request.
        Assert.NotEqual(hostile, value);
        Assert.Matches("^[A-Za-z0-9_-]{1,64}$", value);
    }
}
