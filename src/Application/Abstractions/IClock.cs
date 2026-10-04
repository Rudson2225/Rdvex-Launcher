namespace RedeNerd.Application.Abstractions;

/// <summary>
/// Time as a dependency. Anything that stamps a date or measures a duration takes
/// an <see cref="IClock"/> so tests can assert on expiry, lockout, scheduling and
/// backoff without sleeping — which is the difference between a test suite that
/// runs in seconds and one that takes minutes and still flakes.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }

    TimeProvider TimeProvider { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public TimeProvider TimeProvider => TimeProvider.System;
}
