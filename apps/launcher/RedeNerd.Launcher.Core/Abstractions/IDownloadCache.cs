using RedeNerd.Launcher.Core.Domain.Hashing;

namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>
/// Cache de conteudo por hash, independente de instancia.
///
/// <para>
/// Dois modpacks que precisam do mesmo jar baixam uma vez: o objeto e
/// identificado pelo digest, nao pelo caminho, e a integridade e verificada
/// antes de entrar. O cache nunca e a instancia — instancias sao arquivos
/// reais; o cache e a materia-prima de onde eles vem.
/// </para>
/// <para>
/// Layout esperado: <c>cache/objects/&lt;algoritmo&gt;/&lt;2 chars&gt;/&lt;hash&gt;</c>
/// mais <c>cache/metadata/</c> com a procedencia de cada objeto.
/// </para>
/// </summary>
public interface IDownloadCache
{
    string RootDirectory { get; }

    /// <summary>Retorna o caminho do objeto ou nulo (ausente). Quem consome re-verifica ao materializar.</summary>
    Task<string?> TryGetAsync(HashValue key, CancellationToken cancellationToken);

    /// <summary>
    /// Copia a fonte para o cache sob a chave dada. Lanca
    /// <see cref="Domain.Errors.LauncherErrorCode.HashMismatch"/> se a fonte nao bater
    /// com a chave — entrada corrompida nunca entra no cache.
    /// </summary>
    Task PutAsync(string sourceFilePath, HashValue key, CancellationToken cancellationToken);

    Task EvictAsync(HashValue key, CancellationToken cancellationToken);
}
