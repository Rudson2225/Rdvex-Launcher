namespace RedeNerd.Launcher.Core.Domain.Manifest;

/// <summary>
/// Comparacao entre o estado declarado atual e o novo. Update usa este diff
/// para baixar somente o necessario; repair usa a mesma ideia contra o disco.
/// </summary>
public sealed record ManifestDiff
{
    public required IReadOnlyList<ManifestFileEntry> Added { get; init; }

    public required IReadOnlyList<ManifestFileEntry> Removed { get; init; }

    public required IReadOnlyList<ManifestFileEntry> Changed { get; init; }

    public IReadOnlyList<ManifestFileEntry> Unchanged { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasChanges =>
        Added.Count > 0 || Removed.Count > 0 || Changed.Count > 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public int TransferredFileCount => Added.Count + Changed.Count;

    public static ManifestDiff Compute(LauncherManifest from, LauncherManifest to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        var oldByPath = from.Files
            .GroupBy(static file => file.Path, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);

        var newByPath = to.Files
            .GroupBy(static file => file.Path, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);

        var added = new List<ManifestFileEntry>();
        var removed = new List<ManifestFileEntry>();
        var changed = new List<ManifestFileEntry>();
        var unchanged = new List<ManifestFileEntry>();

        foreach (var (path, newFile) in newByPath)
        {
            if (!oldByPath.TryGetValue(path, out var oldFile))
            {
                added.Add(newFile);
            }
            else if (oldFile.DeclaresSameContent(newFile))
            {
                unchanged.Add(oldFile);
            }
            else
            {
                changed.Add(newFile);
            }
        }

        foreach (var (path, oldFile) in oldByPath)
        {
            if (!newByPath.ContainsKey(path))
            {
                removed.Add(oldFile);
            }
        }

        static int ByPath(ManifestFileEntry left, ManifestFileEntry right) =>
            string.CompareOrdinal(left.Path, right.Path);

        added.Sort(ByPath);
        removed.Sort(ByPath);
        changed.Sort(ByPath);
        unchanged.Sort(ByPath);

        return new ManifestDiff
        {
            Added = added,
            Removed = removed,
            Changed = changed,
            Unchanged = unchanged,
        };
    }
}
