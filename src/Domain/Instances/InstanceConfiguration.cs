namespace RedeNerd.Domain.Instances;

/// <summary>
/// Per-instance configuration for memory and Java runtime. Each instance can
/// have its own settings, independent of the global launcher configuration.
/// </summary>
public sealed record InstanceConfiguration
{
    /// <summary>
    /// Minimum memory in megabytes. Must be between 256 and 32768.
    /// </summary>
    public int MinimumMemoryMB { get; init; } = 512;

    /// <summary>
    /// Maximum memory in megabytes. Must be between 512 and 32768.
    /// </summary>
    public int MaximumMemoryMB { get; init; } = 4096;

    /// <summary>
    /// Java major version required (8, 17, 21, etc.). Null means "use launcher default".
    /// </summary>
    public int? JavaMajorVersion { get; init; }

    /// <summary>
    /// Path to a specific Java executable. Null means "let the launcher choose".
    /// </summary>
    public string? JavaExecutablePath { get; init; }

    /// <summary>
    /// Validates the configuration. Throws <see cref="ArgumentException"/> for invalid values.
    /// </summary>
    public void Validate()
    {
        if (MinimumMemoryMB < 256 || MinimumMemoryMB > 32768)
        {
            throw new ArgumentException(
                $"MinimumMemoryMB must be between 256 and 32768, got {MinimumMemoryMB}.",
                nameof(MinimumMemoryMB));
        }

        if (MaximumMemoryMB < 512 || MaximumMemoryMB > 32768)
        {
            throw new ArgumentException(
                $"MaximumMemoryMB must be between 512 and 32768, got {MaximumMemoryMB}.",
                nameof(MaximumMemoryMB));
        }

        if (MinimumMemoryMB > MaximumMemoryMB)
        {
            throw new ArgumentException(
                $"MinimumMemoryMB ({MinimumMemoryMB}) cannot exceed MaximumMemoryMB ({MaximumMemoryMB}).",
                nameof(MinimumMemoryMB));
        }

        if (JavaMajorVersion is < 8 or > 100)
        {
            throw new ArgumentException(
                $"JavaMajorVersion must be between 8 and 100, got {JavaMajorVersion}.",
                nameof(JavaMajorVersion));
        }
    }
}
