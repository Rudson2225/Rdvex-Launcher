namespace RedeNerd.Domain.Modpacks;

/// <summary>
/// Compares version strings with numeric-aware ordering.
///
/// Standard string comparison fails on versions like "1.10.2" vs "1.9.4" because
/// '1.10' < '1.9' lexicographically. This comparer splits on non-digit boundaries
/// and compares numeric segments as integers.
/// </summary>
public static class VersionComparer
{
    private static readonly char[] Separators = ['.', '-', '_', '+'];

    /// <summary>
    /// Compares two version strings numerically.
    /// </summary>
    /// <returns>
    /// -1 if a < b, 0 if a == b, 1 if a > b.
    /// Unknown versions are treated as less than any known version.
    /// </returns>
    public static int Compare(string? a, string? b)
    {
        if (a == b)
        {
            return 0;
        }
        if (a is null)
        {
            return -1;
        }
        if (b is null)
        {
            return 1;
        }

        var partsA = SplitVersion(a);
        var partsB = SplitVersion(b);

        var maxLen = Math.Max(partsA.Length, partsB.Length);
        for (var i = 0; i < maxLen; i++)
        {
            var partA = i < partsA.Length ? partsA[i] : "";
            var partB = i < partsB.Length ? partsB[i] : "";

            var result = CompareParts(partA, partB);
            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }

    /// <summary>
    /// Returns true if version a satisfies the requirement ">= minVersion".
    /// </summary>
    public static bool SatisfiesMin(string? version, string? minVersion)
    {
        if (minVersion is null)
        {
            return true;
        }
        if (version is null)
        {
            return false;
        }
        return Compare(version, minVersion) >= 0;
    }

    /// <summary>
    /// Returns true if version a satisfies the requirement "<= maxVersion".
    /// </summary>
    public static bool SatisfiesMax(string? version, string? maxVersion)
    {
        if (maxVersion is null)
        {
            return true;
        }
        if (version is null)
        {
            return false;
        }
        return Compare(version, maxVersion) <= 0;
    }

    /// <summary>
    /// Returns true if version is within [minVersion, maxVersion] inclusive.
    /// </summary>
    public static bool InRange(string? version, string? minVersion, string? maxVersion)
        => SatisfiesMin(version, minVersion) && SatisfiesMax(version, maxVersion);

    private static string[] SplitVersion(string version)
    {
        // Split on separators but keep separators for reconstruction if needed
        // We use a regex-like approach: split on non-alphanumeric boundaries
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();

        foreach (var c in version)
        {
            if (char.IsDigit(c))
            {
                if (current.Length > 0 && !char.IsDigit(current[^1]))
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                current.Append(c);
            }
            else
            {
                if (current.Length > 0 && char.IsDigit(current[^1]))
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return [.. parts];
    }

        private static int CompareParts(string a, string b)
        {
            // Empty string means the version has no more parts
            // A version without suffix is greater than one with suffix (1.0.0 > 1.0.0-alpha)
            if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b))
            {
                return 0;
            }
            if (string.IsNullOrEmpty(a))
            {
                return 1;
            }
            if (string.IsNullOrEmpty(b))
            {
                return -1;
            }

            // Both numeric
            if (int.TryParse(a, out var numA) && int.TryParse(b, out var numB))
            {
                return numA.CompareTo(numB);
            }

            // One numeric, one not - numeric comes first (1.0 < 1.0-alpha)
            if (int.TryParse(a, out _))
            {
                return -1;
            }
            if (int.TryParse(b, out _))
            {
                return 1;
            }

            // Both non-numeric - string compare
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
}