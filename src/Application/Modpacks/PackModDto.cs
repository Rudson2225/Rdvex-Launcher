namespace Rdvex.Application.Modpacks;

/// <summary>
/// One downloadable mod entry of a pack manifest. Values are nullable so the
/// validator can report a precise missing/invalid field instead of the
/// serializer failing the whole document.
/// </summary>
public sealed record PackModDto
{
    /// <summary>Display name of the mod.</summary>
    public string? Name { get; init; }

    /// <summary>Absolute HTTPS URL of the mod file.</summary>
    public string? Url { get; init; }

    /// <summary>SHA-1 of the mod file: exactly 40 hexadecimal characters.</summary>
    public string? Sha1 { get; init; }
}
