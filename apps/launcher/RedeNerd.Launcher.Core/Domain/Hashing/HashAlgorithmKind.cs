namespace RedeNerd.Launcher.Core.Domain.Hashing;

/// <summary>Algoritmos que o Core aceita em manifest e cache. SHA-256 e o padrao do produto.</summary>
public enum HashAlgorithmKind
{
    Unknown = 0,
    Sha256 = 1,
    Sha512 = 2,
}

public static class HashAlgorithms
{
    public static int HexLength(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Sha256 => 64,
        HashAlgorithmKind.Sha512 => 128,
        _ => 0,
    };

    public static HashAlgorithmKind Parse(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "sha256" => HashAlgorithmKind.Sha256,
        "sha512" => HashAlgorithmKind.Sha512,
        _ => HashAlgorithmKind.Unknown,
    };

    public static string ToAlgorithmName(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Sha256 => "sha256",
        HashAlgorithmKind.Sha512 => "sha512",
        _ => "unknown",
    };

    /// <summary>Valida e normaliza um digest para minusculas. Retorna false em formato invalido.</summary>
    public static bool TryNormalizeHex(HashAlgorithmKind algorithm, string? value, out string normalized)
    {
        normalized = string.Empty;
        var expected = HexLength(algorithm);
        if (expected == 0 || string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[2..];
        }

        if (trimmed.Length != expected || !trimmed.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        normalized = trimmed.ToLowerInvariant();
        return true;
    }

    public static bool IsValidHex(HashAlgorithmKind algorithm, string? value) =>
        TryNormalizeHex(algorithm, value, out _);
}
