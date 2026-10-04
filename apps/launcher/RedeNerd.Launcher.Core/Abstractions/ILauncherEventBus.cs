using RedeNerd.Launcher.Core.Domain.Events;

namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>
/// Barramento de eventos do Core. Qualquer UI assina; nenhuma e conhecida aqui.
///
/// <para>
/// Contrato de isolamento: excecao de um assinante derruba o assinante, nao o
/// publicador nem os demais. Um React renderizando devagar nao pode parar um
/// download, e um plugin com bug nao pode derrubar a UI.
/// </para>
/// </summary>
public interface ILauncherEventBus
{
    void Publish(LauncherEvent notification);

    /// <summary>Retorno descartavel: dispose cancela a assinatura.</summary>
    IDisposable Subscribe(Action<LauncherEvent> handler);
}
