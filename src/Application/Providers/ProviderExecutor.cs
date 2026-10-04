using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Abstractions;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Providers;

/// <summary>
/// Applies timeout, jittered exponential backoff and a circuit breaker around every
/// provider call.
///
/// Implemented here, once, instead of in each adapter so that a provider added next
/// year gets the same failure behaviour as the three that exist today. A caller
/// receives a <see cref="ProviderOutcome{T}"/> — never an exception — because a
/// search must be able to render "CurseForge indisponível" and move on.
/// </summary>
public sealed class ProviderExecutor(
    ILogger<ProviderExecutor> logger,
    IClock clock,
    IOptions<ProviderExecutorOptions> optionsAccessor) : IProviderExecutor
{
    private readonly ProviderExecutorOptions options = optionsAccessor.Value;
    private readonly Dictionary<string, CircuitState> _circuits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public async Task<ProviderOutcome<T>> ExecuteAsync<T>(
        IModpackProvider provider,
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(operation);

        if (!provider.IsEnabled)
        {
            return ProviderOutcome.Fail<T>(
                provider.Id,
                "Provider desativado.",
                isTransient: false,
                TimeSpan.Zero,
                attempts: 0);
        }

        if (IsCircuitOpen(provider.Id, out var openUntil))
        {
            return new ProviderOutcome<T>
            {
                ProviderId = provider.Id,
                Success = false,
                Error = "Circuito aberto.",
                IsTransient = true,
                ShortCircuited = true,
                Latency = TimeSpan.Zero,
                Attempts = 0,
                RetryAfter = openUntil,
            };
        }

        var started = Stopwatch.GetTimestamp();
        var attempt = 0;

        while (true)
        {
            attempt++;
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(options.Timeout);

            try
            {
                var value = await operation(timeoutCts.Token).ConfigureAwait(false);
                RecordSuccess(provider.Id);
                return ProviderOutcome.Ok(
                    provider.Id,
                    value,
                    ElapsedSince(started),
                    attempt);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller cancelled. Not the provider's fault, and not retryable.
                throw;
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                var latency = ElapsedSince(started);
                if (attempt >= options.MaxAttempts)
                {
                    RecordFailure(provider.Id);
                    return ProviderOutcome.Fail<T>(
                        provider.Id,
                        $"Tempo esgotado após {attempt} tentativa(s).",
                        isTransient: true,
                        latency,
                        attempt);
                }

                await DelayAsync(attempt, options.RequestTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (ProviderRateLimitException ex)
            {
                // A 429 is a schedule, not a failure to retry through: the provider has
                // told us exactly when it will take us again, and spending three
                // attempts inside a request we were told to stop making is precisely
                // the behaviour that turns a rate limit into a ban. Recorded as a
                // failure for the circuit's purposes only in the sense that this call
                // produced no value; the provider itself is healthy and reachable,
                // which is what Degraded/Unavailable is for.
                return ProviderOutcome.Fail<T>(
                    provider.Id,
                    Describe(ex),
                    isTransient: true,
                    ElapsedSince(started),
                    attempt,
                    rateLimited: true,
                    retryAfter: ex.RetryAfter is { } wait ? clock.UtcNow + wait : null);
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                var latency = ElapsedSince(started);
                if (attempt >= options.MaxAttempts)
                {
                    RecordFailure(provider.Id);
                    return ProviderOutcome.Fail<T>(
                        provider.Id,
                        Describe(ex),
                        isTransient: true,
                        latency,
                        attempt);
                }

                Log.TransientFailure(logger, provider.Id, operationName, attempt, ex.Message);

                await DelayAsync(attempt, options.RequestTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A 404 for a project id is a fact about the request, not an outage:
                // retrying it wastes the provider's quota and delays the real answer.
                RecordFailure(provider.Id);
                return ProviderOutcome.Fail<T>(
                    provider.Id,
                    Describe(ex),
                    isTransient: false,
                    ElapsedSince(started),
                    attempt);
            }
        }
    }

    /// <summary>
    /// Worth another attempt inside the same call, or not.
    ///
    /// <see cref="HttpStatusCode.TooManyRequests"/> and
    /// <see cref="ProviderRateLimitException"/> are deliberately absent: they are
    /// handled by their own catch above, which does not retry. A 429 retried here
    /// would ignore the provider's <c>Retry-After</c> and burn the rest of the
    /// attempt budget on requests that are certain to be refused.
    /// </summary>
    private static bool IsTransient(Exception ex) => ex switch
    {
        // A status code means the provider answered. Classify by the answer rather than
        // by the exception type: 404 is a project that does not exist, 401 and 403 are
        // credentials or a block, 400 is a request we built wrong. None of those become
        // true on a second identical attempt, and retrying them spends the provider's
        // quota and the caller's time budget to arrive at the same answer.
        HttpRequestException { StatusCode: { } code } => IsTransientStatus(code),

        // No status code means we never got an answer: the connection failed, the socket
        // was closed mid-body, the name did not resolve. Retrying that is the entire
        // point of the backoff.
        HttpRequestException => true,

        TaskCanceledException => true,
        IOException => true,
        _ => ex.InnerException is not null && IsTransient(ex.InnerException),
    };

    private static bool IsTransientStatus(HttpStatusCode code) => code switch
    {
        // The provider's own schedule. Handled by the catch above, and listed here only
        // so that it can never be reached by a future status check that forgets it.
        HttpStatusCode.TooManyRequests => false,

        // 4xx: the request is the problem and repeating it verbatim changes nothing.
        HttpStatusCode.BadRequest => false,
        HttpStatusCode.Unauthorized => false,
        HttpStatusCode.Forbidden => false,
        HttpStatusCode.NotFound => false,
        HttpStatusCode.MethodNotAllowed => false,
        HttpStatusCode.NotAcceptable => false,
        HttpStatusCode.Conflict => false,
        HttpStatusCode.Gone => false,
        HttpStatusCode.RequestedRangeNotSatisfiable => false,
        HttpStatusCode.UnprocessableEntity => false,

        // The provider was asked something reasonable and could not do it right now.
        HttpStatusCode.RequestTimeout => true,
        HttpStatusCode.InternalServerError => true,
        HttpStatusCode.NotImplemented => false,
        HttpStatusCode.BadGateway => true,
        HttpStatusCode.ServiceUnavailable => true,
        HttpStatusCode.GatewayTimeout => true,
        HttpStatusCode.InsufficientStorage => true,
        _ => (int)code >= 500,
    };

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}.",
        ProviderRateLimitException { RetryAfter: { } retryAfter } =>
            $"Limite de requisições atingido. Tente novamente após {retryAfter.TotalSeconds:0}s.",
        ProviderRateLimitException => "Limite de requisições atingido. Tente novamente em instantes.",
        _ => ex.Message,
    };

    private async Task DelayAsync(int attempt, TimeSpan baseDelay, CancellationToken cancellationToken)
    {
        // Full jitter: without it, N clients that failed at the same instant retry at
        // the same instant and reproduce the outage they are recovering from.
        var ceiling = Math.Min(
            baseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1),
            options.MaxBackoff.TotalMilliseconds);
        var delay = TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * ceiling);

        Log.RetryDelay(logger, delay.TotalMilliseconds);
        await Task.Delay(delay, clock.TimeProvider, cancellationToken).ConfigureAwait(false);
    }

    private bool IsCircuitOpen(string providerId, out DateTimeOffset? openUntil)
    {
        lock (_gate)
        {
            if (_circuits.TryGetValue(providerId, out var state) && state.OpenUntil > clock.UtcNow)
            {
                openUntil = state.OpenUntil;
                return true;
            }
        }

        openUntil = null;
        return false;
    }

    private void RecordSuccess(string providerId)
    {
        lock (_gate)
        {
            if (_circuits.Remove(providerId))
            {
                Log.CircuitClosed(logger, providerId);
            }
        }
    }

    private void RecordFailure(string providerId)
    {
        lock (_gate)
        {
            var state = _circuits.GetValueOrDefault(providerId) ?? new CircuitState();
            state.ConsecutiveFailures++;
            state.OpenUntil = state.ConsecutiveFailures >= options.CircuitBreakerThreshold
                ? clock.UtcNow + options.CircuitBreakerBreakDuration
                : default;

            if (state.OpenUntil != default)
            {
                state.ConsecutiveFailures = 0;
                Log.CircuitOpened(logger, providerId, options.CircuitBreakerBreakDuration);
            }

            _circuits[providerId] = state;
        }
    }

    private static TimeSpan ElapsedSince(long startedTimestamp) =>
        Stopwatch.GetElapsedTime(startedTimestamp);

    private sealed class CircuitState
    {
        public int ConsecutiveFailures { get; set; }

        public DateTimeOffset OpenUntil { get; set; }
    }
}

/// <summary>Raised when a provider signals 429. Carries the server's own hint when present.</summary>
public sealed class ProviderRateLimitException : Exception
{
    public ProviderRateLimitException(string message, TimeSpan? retryAfter = null)
        : base(message) => RetryAfter = retryAfter;

    public TimeSpan? RetryAfter { get; }
}

public sealed class ProviderExecutorOptions
{
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Total budget for a call, retries included. Prevents a "retry storm".</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(45);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(8);

    public int MaxAttempts { get; set; } = 3;

    public int CircuitBreakerThreshold { get; set; } = 5;

    public TimeSpan CircuitBreakerBreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}
