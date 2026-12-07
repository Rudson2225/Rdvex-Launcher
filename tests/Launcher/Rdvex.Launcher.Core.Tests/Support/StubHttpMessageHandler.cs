using System.Net;
using System.Text;

namespace Rdvex.Launcher.Core.Tests.Support;

/// <summary>
/// <see cref="HttpMessageHandler"/> de teste: conta chamadas e guarda URI e
/// User-Agent sem expor o <see cref="HttpRequestMessage"/> ja descartado.
/// </summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> send)
        : this((request, _) => Task.FromResult(send(request)))
    {
    }

    public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
        _send = send;
    }

    public int RequestCount { get; private set; }

    public List<string> RequestUris { get; } = [];

    public List<string> UserAgents { get; } = [];

    public static HttpResponseMessage Ok(string body, string mediaType = "application/json") =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, mediaType),
        };

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RequestCount++;
        RequestUris.Add(request.RequestUri?.ToString() ?? string.Empty);
        UserAgents.Add(request.Headers.TryGetValues("User-Agent", out var values)
            ? string.Join(" ", values)
            : string.Empty);

        return _send(request, cancellationToken);
    }
}
