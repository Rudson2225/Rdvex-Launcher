using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace RedeNerd.IntegrationTests;

internal sealed class LocalArtifactServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly ConcurrentDictionary<string, byte[]> _artifacts = new(StringComparer.Ordinal);

    // Fault script and counters. Requests are answered one at a time by the serve loop, and
    // tests finish writing a script before they ask for anything, but the lock keeps the
    // counters honest if that ever changes.
    private readonly Dictionary<string, Queue<ScriptedResponse>> _script = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _requests = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public string BaseUrl { get; }

    public LocalArtifactServer()
    {
        _listener = StartOnFreePort();
        BaseUrl = _listener.Prefixes.First();
        _ = Task.Run(ServeAsync);
    }

    public void Add(string path, byte[] content) =>
        _artifacts[path] = content;

    public string UrlFor(string path) =>
        $"{BaseUrl}{path.TrimStart('/')}";

    /// <summary>How often the origin was asked for a path: retry storms and silent skips
    /// both show up here.</summary>
    public int RequestsFor(string path)
    {
        lock (_gate)
        {
            return _requests.GetValueOrDefault(Normalize(path));
        }
    }

    /// <summary>Answers the next <paramref name="times"/> requests for a path with
    /// <paramref name="statusCode"/> before falling back to the stored artifact.</summary>
    public void FailNext(string path, HttpStatusCode statusCode, int times = 1, TimeSpan? retryAfter = null)
    {
        lock (_gate)
        {
            for (var i = 0; i < times; i++)
            {
                Script(path, new ScriptedResponse((int)statusCode, retryAfter));
            }
        }
    }

    /// <summary>Answers the next <paramref name="times"/> requests for a path by declaring the
    /// full length and then hanging up halfway through the body.</summary>
    public void TruncateNext(string path, int times = 1)
    {
        lock (_gate)
        {
            for (var i = 0; i < times; i++)
            {
                Script(path, new ScriptedResponse(200, RetryAfter: null));
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _listener.Stop();
        }
        catch (Exception)
        {
        }

        _listener.Close();
    }

    private static string Normalize(string path) => $"/{path.TrimStart('/')}";

    private void Script(string path, ScriptedResponse response)
    {
        var key = Normalize(path);
        if (!_script.TryGetValue(key, out var queue))
        {
            queue = new Queue<ScriptedResponse>();
            _script[key] = queue;
        }

        queue.Enqueue(response);
    }

    private static HttpListener StartOnFreePort()
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{Random.Shared.Next(20000, 65000)}/");

            try
            {
                listener.Start();
                return listener;
            }
            catch (Exception)
            {
                listener.Close();
            }
        }

        throw new InvalidOperationException("Nenhuma porta de loopback livre para o servidor de artefatos.");
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            try
            {
                Respond(context);
            }
            catch (Exception)
            {
            }
        }
    }

    private void Respond(HttpListenerContext context)
    {
        var path = context.Request.Url?.AbsolutePath ?? "/";

        ScriptedResponse? scripted;
        lock (_gate)
        {
            _requests[path] = _requests.GetValueOrDefault(path) + 1;
            scripted = _script.TryGetValue(path, out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
        }

        Console.WriteLine($"{DateTime.UtcNow:HH:mm:ss.fff} server received {path} scripted={scripted is not null}");
        if (scripted is not null)
        {
            ServeScripted(context, path, scripted);
            Console.WriteLine($"{DateTime.UtcNow:HH:mm:ss.fff} server closed scripted response {path}");
            return;
        }

        if (_artifacts.TryGetValue(path, out var content))
        {
            context.Response.StatusCode = (int)HttpStatusCode.OK;
            context.Response.ContentLength64 = content.Length;
            context.Response.OutputStream.Write(content, 0, content.Length);
        }
        else
        {
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            context.Response.ContentLength64 = 0;
        }

        context.Response.Close();
    }

    private void ServeScripted(HttpListenerContext context, string path, ScriptedResponse scripted)
    {
        if (scripted.StatusCode != (int)HttpStatusCode.OK)
        {
            context.Response.StatusCode = scripted.StatusCode;
            if (scripted.RetryAfter is { } delay)
            {
                context.Response.Headers.Add("Retry-After", ((int)delay.TotalSeconds).ToString(CultureInfo.InvariantCulture));
            }

            context.Response.ContentLength64 = 0;
            context.Response.Close();
            return;
        }

        // Truncation: the length promise covers the whole file, the connection carries half
        // of it. The client has to notice on its own — that is the behaviour under test.
        var body = _artifacts.TryGetValue(path, out var artifact) ? artifact : new byte[256];
        context.Response.StatusCode = (int)HttpStatusCode.OK;
        context.Response.ContentLength64 = body.Length;
        context.Response.OutputStream.Write(body, 0, Math.Max(1, body.Length / 2));

        // Abort() resets the connection at once. Close() leaves the socket open with the
        // declared length unsatisfied, and the client then sits waiting for bytes that are
        // never coming — which would measure the test harness, not the engine.
        context.Response.Abort();
    }

    /// <summary>200 here means "claim the length, deliver half"; anything else is the
    /// status the client gets.</summary>
    private sealed record ScriptedResponse(int StatusCode, TimeSpan? RetryAfter);
}
