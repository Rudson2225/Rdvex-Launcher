namespace Rdvex.Launcher.Core.Abstractions.Instances;

/// <summary>Persistencia das preferencias por instancia.</summary>
public interface IInstanceSettingsStore
{
    /// <summary>
    /// Le as preferencias da instancia. Arquivo ausente, JSON invalido ou valores
    /// fora da faixa devolvem os defaults (todos os campos nulos = usar global).
    /// </summary>
    Task<InstanceSettings> LoadAsync(string instanceId, CancellationToken cancellationToken = default);

    /// <summary>Grava as preferencias normalizadas; cria a pasta da instancia se necessario.</summary>
    Task SaveAsync(
        string instanceId,
        InstanceSettings settings,
        CancellationToken cancellationToken = default);
}
