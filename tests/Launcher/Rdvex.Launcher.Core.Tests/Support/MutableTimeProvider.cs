namespace Rdvex.Launcher.Core.Tests.Support;

/// <summary>Relogio controlado para testar TTL de cache sem esperar.</summary>
internal sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow += delta;
}
