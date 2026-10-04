using System.Security.Cryptography;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Hashing;

namespace RedeNerd.Launcher.Core.Infrastructure.Hashing;

/// <summary>
/// SHA-256/SHA-512 em streaming, com hash durante a leitura: um arquivo de 4 GB
/// e verificado numa unica passada, sem reabrir para um segundo hash.
/// </summary>
public sealed class StreamingHashVerifier : IHashVerifier
{
    private readonly IFileSystem _fileSystem;

    public StreamingHashVerifier(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
    }

    public async Task<HashValue> ComputeAsync(Stream stream, HashAlgorithmKind algorithm, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var bytes = algorithm switch
        {
            HashAlgorithmKind.Sha256 => await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false),
            HashAlgorithmKind.Sha512 => await SHA512.HashDataAsync(stream, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Algoritmo de hash nao suportado."),
        };

        return new HashValue(algorithm, Convert.ToHexStringLower(bytes));
    }

    public async Task<bool> VerifyAsync(Stream stream, HashValue expected, CancellationToken cancellationToken)
    {
        var actual = await ComputeAsync(stream, expected.Algorithm, cancellationToken).ConfigureAwait(false);
        return actual.Hex.Equals(expected.Hex, StringComparison.Ordinal);
    }

    public async Task<HashValue> ComputeFileAsync(string path, HashAlgorithmKind algorithm, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await ComputeAsync(stream, algorithm, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> VerifyFileAsync(string path, HashValue expected, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await VerifyAsync(stream, expected, cancellationToken).ConfigureAwait(false);
    }
}
