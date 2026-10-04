namespace RedeNerd.Launcher.Core.Application;

/// <summary>
/// <see cref="IProgress{T}"/> que chama o handler na hora.
///
/// <para>
/// O <c>Progress&lt;T&gt;</c> do BCL publica na SynchronizationContext do
/// chamador — perfeito para UI, impossivel de testar deterministicamente e
/// lento para log. Aqui o progresso roda inline na thread do motor, e quem
/// precisa enfileirar para renderizar faz isso na ponta.
/// </para>
/// </summary>
internal sealed class SynchronousProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;

    public SynchronousProgress(Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
    }

    public void Report(T value) => _handler(value);
}
