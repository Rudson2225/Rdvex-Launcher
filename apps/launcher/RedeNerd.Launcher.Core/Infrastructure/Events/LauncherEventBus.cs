using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Events;

namespace RedeNerd.Launcher.Core.Infrastructure.Events;

/// <summary>
/// Barramento sincrono e thread-safe.
///
/// <para>
/// Handlers rodam na thread que publica (a de download/instalacao) e cada um e
/// isolado: excecao de um assinante vira log de warning, nao propaga. Quem
/// precisa desacoplar (UI que renderiza) assina e enfileira por conta propria —
/// o Core nao conhece SynchronizationContext nem dispatcher de framework nenhum.
/// </para>
/// </summary>
public sealed class LauncherEventBus : ILauncherEventBus
{
    private readonly object _gate = new();
    private readonly ILauncherLog _log;
    private readonly List<Action<LauncherEvent>> _handlers = [];

    public LauncherEventBus(ILauncherLog? log = null)
    {
        _log = log ?? NullLauncherLog.Instance;
    }

    public void Publish(LauncherEvent notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        Action<LauncherEvent>[] snapshot;
        lock (_gate)
        {
            if (_handlers.Count == 0)
            {
                return;
            }

            snapshot = [.. _handlers];
        }

        foreach (var handler in snapshot)
        {
            try
            {
                handler(notification);
            }
            catch (Exception exception)
            {
                _log.Warning(
                    "events",
                    $"Assinante de evento falhou e foi ignorado: {exception.GetType().Name}",
                    new Dictionary<string, object?> { ["handler"] = handler.Method.Name });
            }
        }
    }

    public IDisposable Subscribe(Action<LauncherEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            _handlers.Add(handler);
        }

        return new Subscription(this, handler);
    }

    private void Unsubscribe(Action<LauncherEvent> handler)
    {
        lock (_gate)
        {
            _handlers.Remove(handler);
        }
    }

    private sealed class Subscription : IDisposable
    {
        private LauncherEventBus? _bus;
        private readonly Action<LauncherEvent> _handler;

        public Subscription(LauncherEventBus bus, Action<LauncherEvent> handler)
        {
            _bus = bus;
            _handler = handler;
        }

        public void Dispose()
        {
            var bus = Interlocked.Exchange(ref _bus, null);
            bus?.Unsubscribe(_handler);
        }
    }
}
