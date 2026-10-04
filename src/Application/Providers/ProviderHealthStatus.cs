using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Application.Providers;

public enum ProviderHealthStatus
{
    Healthy = 0,
    Degraded = 1,
    Unavailable = 2,
    Disabled = 3,
    NotConfigured = 4,
}

public sealed record ProviderHealth
{
    public required string ProviderId { get; init; }

    public string? DisplayName { get; init; }

    public ProviderHealthStatus Status { get; init; }

    public bool Enabled { get; init; }

    public string? Message { get; init; }

    public TimeSpan? Latency { get; init; }

    public DateTimeOffset? LastCheckedAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    public int ConsecutiveFailures { get; init; }

    public DateTimeOffset? RetryAfter { get; init; }

    /// <summary>
    /// Non-secret proof that a key exists, e.g. <c>sha256:ab12cd34</c>. The full
    /// key is never returned by any endpoint, in any environment.
    /// </summary>
    public string? CredentialFingerprint { get; init; }

    public ProviderCapabilities Capabilities { get; init; }
}

/// <summary>
/// The set of providers available to this process, resolved from configuration and
/// persisted state rather than from the composition root. This is what makes
/// "activate / deactivate a provider" an admin action instead of a deployment.
/// </summary>
public interface IModpackProviderRegistry
{
    IReadOnlyList<IModpackProvider> GetEnabled();

    IReadOnlyList<IModpackProvider> GetAll();

    bool TryGet(string providerId, out IModpackProvider provider);

    Task<IReadOnlyList<ProviderHealth>> GetHealthAsync(CancellationToken cancellationToken);

    Task<ProviderHealth> ProbeAsync(string providerId, CancellationToken cancellationToken);
}

/// <summary>
/// Wraps a provider call with the resilience policy every provider needs: timeout,
/// bounded retry with jittered backoff, and a circuit breaker.
///
/// A provider that is down must degrade the search box, not the launcher. That
/// guarantee lives here rather than in each adapter, so a new provider inherits it
/// instead of having to remember it.
/// </summary>
public interface IProviderExecutor
{
    Task<ProviderOutcome<T>> ExecuteAsync<T>(
        IModpackProvider provider,
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken cancellationToken);
}

public sealed record ProviderOutcome<T>
{
    public required string ProviderId { get; init; }

    public required bool Success { get; init; }

    public T? Value { get; init; }

    public string? Error { get; init; }

    public bool IsTransient { get; init; }

    public TimeSpan Latency { get; init; }

    public int Attempts { get; init; }

    /// <summary>True when a circuit breaker is open and the call was not attempted.</summary>
    public bool ShortCircuited { get; init; }

    public bool RateLimited { get; init; }

    public DateTimeOffset? RetryAfter { get; init; }
}

public static class ProviderOutcome
{
    public static ProviderOutcome<T> Ok<T>(string providerId, T value, TimeSpan latency, int attempts) => new()
    {
        ProviderId = providerId,
        Success = true,
        Value = value,
        Latency = latency,
        Attempts = attempts,
    };

    public static ProviderOutcome<T> Fail<T>(
        string providerId,
        string error,
        bool isTransient,
        TimeSpan latency,
        int attempts,
        bool rateLimited = false,
        DateTimeOffset? retryAfter = null) => new()
    {
        ProviderId = providerId,
        Success = false,
        Error = error,
        IsTransient = isTransient,
        Latency = latency,
        Attempts = attempts,
        RateLimited = rateLimited,
        RetryAfter = retryAfter,
    };
}
