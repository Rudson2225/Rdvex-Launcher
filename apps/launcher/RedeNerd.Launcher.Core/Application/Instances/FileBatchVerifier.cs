using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Manifest;
using RedeNerd.Launcher.Core.Domain.Paths;

namespace RedeNerd.Launcher.Core.Application.Instances;

/// <summary>
/// Verifica um lote de entradas do manifest contra um diretorio raiz (staging
/// ou a instancia depois do commit).
///
/// <para>
/// Existe para que install, update e repair perguntem a mesma coisa com a
/// mesma implementacao: existe, tamanho bate, hash bate. Codigo de verificacao
/// duplicado e codigo que diverge — e verificacao que diverge e repair errado.
/// </para>
/// </summary>
public sealed class FileBatchVerifier
{
    private readonly IFileSystem _fileSystem;
    private readonly IHashVerifier _hashVerifier;

    public FileBatchVerifier(IFileSystem fileSystem, IHashVerifier hashVerifier)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(hashVerifier);
        _fileSystem = fileSystem;
        _hashVerifier = hashVerifier;
    }

    /// <summary>Lista de problemas no formato "<c>caminho: detalhe</c>". Vazia = tudo certo.</summary>
    public async Task<IReadOnlyList<string>> VerifyAsync(
        string rootDirectory,
        IReadOnlyList<ManifestFileEntry> entries,
        bool verifyHashes,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(entries);

        var problems = new List<string>();

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullPath = PathRule.ResolveUnder(rootDirectory, entry.Path);

            if (!_fileSystem.FileExists(fullPath))
            {
                // Mesmo criterio do InstanceVerifier: obrigatorio que faltou e
                // problema; opcional (fornecido pelo usuario) pode faltar.
                if (entry.IsRequired)
                {
                    problems.Add($"{entry.Path}: ausente");
                }

                continue;
            }

            var length = _fileSystem.GetFileLength(fullPath);
            if (entry.Size > 0 && length != entry.Size)
            {
                problems.Add($"{entry.Path}: tamanho {length} != {entry.Size}");
                continue;
            }

            if (!verifyHashes || entry.StrongestHash is not { } expected)
            {
                continue;
            }

            try
            {
                await using var stream = _fileSystem.OpenRead(fullPath);
                var actual = await _hashVerifier
                    .ComputeAsync(stream, expected.Algorithm, cancellationToken)
                    .ConfigureAwait(false);

                if (!actual.Hex.Equals(expected.Hex, StringComparison.Ordinal))
                {
                    problems.Add($"{entry.Path}: hash divergente");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{entry.Path}: ilegivel ({exception.GetType().Name})");
            }
        }

        return problems;
    }
}
