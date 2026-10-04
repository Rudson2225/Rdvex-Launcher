using RedeNerd.Application.Abstractions;

namespace RedeNerd.UnitTests.Providers;

/// <summary>
/// A clock the test moves by hand.
/// </summary>
/// <remarks>
/// Time as a value, delays as reality. A limiter test needs to place itself at a
/// specific moment ("the window has just reset", "the pause expires in 30 seconds"),
/// which is a question about <see cref="UtcNow"/> and not about sleeping. The actual
/// delays the limiter asks for are small and real: a policy of 100 requests/second
/// waits 10 ms for a token, which is fast enough to assert on and short enough not to
/// make the suite slower than the thing it verifies.
/// </remarks>
internal sealed class TestClock : IClock
{
    private readonly Lock gate = new();
    private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public DateTimeOffset UtcNow
    {
        get
        {
            lock (gate)
            {
                return now;
            }
        }
    }

    public TimeProvider TimeProvider => TimeProvider.System;

    public void Advance(TimeSpan amount)
    {
        lock (gate)
        {
            now += amount;
        }
    }
}
