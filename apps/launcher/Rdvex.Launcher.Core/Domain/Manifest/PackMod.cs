namespace Rdvex.Launcher.Core.Domain.Manifest;

/// <summary>
/// Uma entrada de mod do manifest de pack. Valores anulaveis para o validador
/// apontar o campo exato que faltou ou esta invalido, em vez de o serializador
/// recusar o documento inteiro.
/// </summary>
public sealed record PackMod
{
    /// <summary>Nome de exibicao do mod.</summary>
    public string? Name { get; init; }

    /// <summary>URL https absoluta do arquivo do mod.</summary>
    public string? Url { get; init; }

    /// <summary>SHA-1 do arquivo do mod: exatamente 40 caracteres hexadecimais.</summary>
    public string? Sha1 { get; init; }
}
