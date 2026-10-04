using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RedeNerd.Application.Providers;

namespace RedeNerd.Infrastructure.Providers.Http;

/// <summary>
/// An error from a third-party provider, already normalised.
///
/// Provider adapters throw this instead of letting an <see cref="HttpRequestException"/>
/// escape, because the raw exception carries two things that must not reach a log or a
/// client: the request URI, which can contain a query string the provider considers
/// private, and the provider's own body, which can contain a message written for
/// developers of that provider rather than for our users. The message here is ours.
/// </summary>
public sealed class ProviderHttpException(
    string providerId,
    string message,
    HttpStatusCode? statusCode = null,
    bool isTransient = false,
    Exception? innerException = null) : Exception(message, innerException)
{
    public string ProviderId { get; } = providerId;

    public HttpStatusCode? StatusCode { get; } = statusCode;

    /// <summary>Worth another attempt, decided by status class rather than by provider.</summary>
    public bool IsTransient { get; } = isTransient;
}

/// <summary>
/// The HTTP behaviour every provider shares: pacing, error normalisation, 429
/// detection and quota accounting.
///
/// Written once because these are exactly the details that differ by accident between
/// adapters — one of them retries a 429, another leaks the response body into an
/// exception message, a third forgets the User-Agent — and the differences are
/// invisible until a provider bans the deployment or a log leaks something.
/// </summary>
public static class ProviderHttp
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Adds the User-Agent a provider requires to identify callers.</summary>
    public static void ApplyUserAgent(HttpRequestMessage request, string userAgent)
    {
        if (!string.IsNullOrWhiteSpace(userAgent) && request.Headers.UserAgent.Count == 0)
        {
            request.Headers.UserAgent.ParseAdd(userAgent);
        }
    }

    /// <summary>
    /// Performs a GET and maps the response onto the canonical model.
    ///
    /// Returns <c>null</c> for 404, which is a fact about the request rather than an
    /// error: a search card for a project deleted an hour ago should vanish, not fail
    /// the page.
    /// </summary>
    public static async Task<T?> GetJsonAsync<T>(
        HttpClient client,
        string providerId,
        string path,
        Action<HttpRequestMessage>? configureRequest,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        configureRequest?.Invoke(request);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            // The URI is deliberately not included: it is provider-specific and may
            // carry a query the provider treats as private.
            throw new ProviderHttpException(providerId, "Falha de comunicação com o provider.", isTransient: true, innerException: ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderHttpException(providerId, "O provider demorou demais para responder.", isTransient: true, innerException: ex);
        }

        using (response)
        {
            // Pacing and quota accounting already happened in the rate-limit handler;
            // this layer only translates the response.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return default;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw Translate(providerId, response);
            }

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                return await JsonSerializer.DeserializeAsync<T>(stream, Json, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                // A shape we do not recognise is a provider change, not a transient
                // fault: retrying the same bytes will not help, and the log needs to say
                // so without quoting the payload, which is unbounded and untrusted.
                throw new ProviderHttpException(
                    providerId,
                    "Resposta do provider em formato não reconhecido.",
                    response.StatusCode,
                    isTransient: false,
                    ex);
            }
        }
    }

    /// <summary>
    /// GET where "no such thing" is a legitimate answer rather than an error.
    /// </summary>
    /// <remarks>
    /// A lookup by identifier is asked "does this exist?", and "no" is a result. Some
    /// providers answer that with a 404; others answer 400 when the id is not even
    /// shaped like one of their own. Both mean the same thing to a caller, who wants a
    /// null and a search card that says "not found" — not an exception that a fan-out
    /// search turns into a failed source.
    ///
    /// Only the two "you asked for something that is not here" statuses are absorbed.
    /// Everything else — 401, 403, 5xx, a shape we do not recognise — still throws,
    /// because those are facts about the integration rather than about the identifier.
    /// </remarks>
    public static async Task<T?> GetJsonOrNullAsync<T>(
        HttpClient client,
        string providerId,
        string path,
        Action<HttpRequestMessage>? configureRequest,
        CancellationToken cancellationToken)
    {
        try
        {
            return await GetJsonAsync<T>(client, providerId, path, configureRequest, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderHttpException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return default;
        }
    }

    /// <summary>GET returning a required value: a 404 here is a genuine error.</summary>
    public static async Task<T> GetRequiredJsonAsync<T>(
        HttpClient client,
        string providerId,
        string path,
        Action<HttpRequestMessage>? configureRequest,
        CancellationToken cancellationToken)
    {
        var value = await GetJsonAsync<T>(client, providerId, path, configureRequest, cancellationToken)
            .ConfigureAwait(false);

        if (value is null)
        {
            throw new ProviderHttpException(providerId, "Recurso não encontrado no provider.", HttpStatusCode.NotFound);
        }

        return value;
    }

    private static Exception Translate(string providerId, HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ReadRetryAfter(response);
            return new ProviderRateLimitException(
                $"O provider {providerId} limitou a taxa de requisições.",
                retryAfter);
        }

        var transient = (int)response.StatusCode is >= 500 or 408 or 429;

        return new ProviderHttpException(
            providerId,
            $"O provider {providerId} respondeu {(int)response.StatusCode} ({response.ReasonPhrase}).",
            response.StatusCode,
            isTransient: transient);
    }

    /// <summary>
    /// Reads the provider's own retry hint.
    ///
    /// Both spellings are accepted because both exist in the wild: the standard
    /// <c>Retry-After</c>, which may be seconds or an HTTP date, and the delta-seconds
    /// form some CDNs send under the same name.
    /// </summary>
    public static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static int? ReadIntHeader(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var values))
        {
            return null;
        }

        foreach (var value in values)
        {
            if (int.TryParse(value, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }
}
