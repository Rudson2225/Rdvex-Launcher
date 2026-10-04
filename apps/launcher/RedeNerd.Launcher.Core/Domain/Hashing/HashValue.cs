namespace RedeNerd.Launcher.Core.Domain.Hashing;

/// <summary>
/// Digest identificado. Vale como chave de cache ("o mesmo arquivo em dois
/// modpacks") e como comparacao de conteudo entre manifests, sem precisar
/// adivinhar qual dos dois hashes usar.
/// </summary>
public readonly record struct HashValue
{
    public HashValue(HashAlgorithmKind algorithm, string hex)
    {
        if (!HashAlgorithms.TryNormalizeHex(algorithm, hex, out var normalized))
        {
            throw new FormatException(
                $"Digest {HashAlgorithms.ToAlgorithmName(algorithm)} invalido: deve ter {HashAlgorithms.HexLength(algorithm)} caracteres hexadecimais.");
        }

        Algorithm = algorithm;
        Hex = normalized;
    }

    public HashAlgorithmKind Algorithm { get; }

    public string Hex { get; }

    public static HashValue Sha256(string hex) => new(HashAlgorithmKind.Sha256, hex);

    public static HashValue Sha512(string hex) => new(HashAlgorithmKind.Sha512, hex);

    public static bool TryCreate(HashAlgorithmKind algorithm, string? hex, out HashValue value)
    {
        if (HashAlgorithms.TryNormalizeHex(algorithm, hex, out var normalized))
        {
            value = new HashValue(algorithm, normalized);
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Comparacao em tempo constante: digest e dado sensivel a timing.</summary>
    public bool Matches(string candidateHex)
    {
        if (!HashAlgorithms.TryNormalizeHex(Algorithm, candidateHex, out var normalized))
        {
            return false;
        }

        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(Hex),
            System.Text.Encoding.ASCII.GetBytes(normalized));
    }

    public override string ToString() => $"{HashAlgorithms.ToAlgorithmName(Algorithm)}:{Hex}";
}
