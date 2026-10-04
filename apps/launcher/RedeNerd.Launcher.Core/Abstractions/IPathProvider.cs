namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>
/// Onde o launcher grava suas coisas. Derivado de <see cref="IPlatform"/>, nao
/// de caminho hardcoded: no Android a raiz vem do diretorio de aplicacao, no
/// desktop de AppData/XDG, e o Core so enxerga estes nomes.
/// </summary>
public interface IPathProvider
{
    /// <summary>Raiz de todos os dados do launcher.</summary>
    string RootDirectory { get; }

    string InstancesDirectory { get; }

    string CacheDirectory { get; }

    string BackupsDirectory { get; }

    string LogsDirectory { get; }

    string GetInstanceDirectory(string instanceId);

    /// <summary>Diretorio de staging de uma instalacao nova (fora da instancia final).</summary>
    string GetStagingDirectory(string instanceId);
}
