namespace Rdvex.Application.Modpacks;

/// <summary>
/// Outcome of converting an external pack format into the internal
/// <see cref="PackManifestDto"/>.
///
/// <para>
/// Conversion never fails for a manifest that the strict validator would reject:
/// missing loader digests, skipped files and unsupported loaders travel in
/// <see cref="Issues"/> so the caller can show them and decide whether the pack
/// can still be published.
/// </para>
/// </summary>
public sealed record PackManifestConversionResult(
    PackManifestDto Manifest,
    IReadOnlyList<PackManifestIssue> Issues);
