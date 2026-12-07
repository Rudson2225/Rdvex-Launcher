namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Consulta de execucao usada por operacoes destrutivas (excluir) para nao
/// remover uma instancia com a JVM viva.
///
/// <para>
/// Separado de <see cref="LaunchService"/> para que o ciclo de vida funcione
/// sem Java/processos registrados: sem probe, a presenca de <c>instance.lock</c>
/// ainda bloqueia a exclusao.
/// </para>
/// </summary>
public interface IInstanceRuntimeProbe
{
    Task<InstanceRuntimeStatus> GetStatusAsync(string instanceId, CancellationToken cancellationToken = default);
}
