using RedeNerd.Launcher.Core.Domain.Hashing;

namespace RedeNerd.Launcher.Core.Domain.Manifest;

/// <summary>
/// Um arquivo que precisa existir na instancia, com a origem e a prova de
/// integridade dele.
///
/// <para>
/// Caminho e sempre relativo a raiz da instancia e com <c>/</c> — nunca
/// absoluto, nunca com separador de plataforma (validado por
/// <see cref="Paths.PathRule.Normalize"/>). Hash e obrigatorio quando ha URL:
/// sem hash nao ha como provar que o conteudo baixado e o esperado, e o
/// install recusa trabalhar no escuro.
/// </para>
/// </summary>
public sealed record ManifestFileEntry
{
    public required string Path { get; init; }

    /// <summary>Origem dos bytes. Nula apenas para arquivo que o usuario fornece manualmente.</summary>
    public string? Url { get; init; }

    public long Size { get; init; }

    public string? Sha256 { get; init; }

    public string? Sha512 { get; init; }

    /// <summary>Quando falso o arquivo pode faltar sem falhar a instalacao.</summary>
    public bool IsRequired { get; init; } = true;

    /// <summary>Digest mais forte declarado. SHA-512 ganha de SHA-256 quando os dois existem.</summary>
    public HashValue? StrongestHash =>
        Sha512 is not null && HashAlgorithms.TryNormalizeHex(HashAlgorithmKind.Sha512, Sha512, out var sha512)
            ? new HashValue(HashAlgorithmKind.Sha512, sha512)
            : Sha256 is not null && HashAlgorithms.TryNormalizeHex(HashAlgorithmKind.Sha256, Sha256, out var sha256)
                ? new HashValue(HashAlgorithmKind.Sha256, sha256)
                : null;

    /// <summary>
    /// Mesmo conteudo declarado? Dois hashes do mesmo algoritmo valem mais do
    /// que tamanho igual: tamanho muda sozinho quando um mirror corrige um
    /// arquivo, mas o hash e a prova.
    /// </summary>
    public bool DeclaresSameContent(ManifestFileEntry other)
    {
        ArgumentNullException.ThrowIfNull(other);

        var mine = StrongestHash;
        var theirs = other.StrongestHash;

        if (mine is not null && theirs is not null)
        {
            return mine.Value == theirs.Value && mine.Value.Algorithm == theirs.Value.Algorithm;
        }

        return Size > 0 && Size == other.Size;
    }
}
