using RedeNerd.Launcher.Core.Domain.Hashing;

namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>
/// Verificacao de integridade. Streaming: um arquivo de 4 GB e hasheado durante
/// a leitura, sem segunda passada.
/// </summary>
public interface IHashVerifier
{
    Task<HashValue> ComputeAsync(Stream stream, HashAlgorithmKind algorithm, CancellationToken cancellationToken);

    Task<bool> VerifyAsync(Stream stream, HashValue expected, CancellationToken cancellationToken);

    /// <summary>Conveniencia para caminho ja resolvido — abre, hasheia e fecha.</summary>
    Task<HashValue> ComputeFileAsync(string path, HashAlgorithmKind algorithm, CancellationToken cancellationToken);

    Task<bool> VerifyFileAsync(string path, HashValue expected, CancellationToken cancellationToken);
}
