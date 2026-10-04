namespace RedeNerd.Application.Instances;

/// <summary>
/// Abstraction for resolving a Java runtime. The Infrastructure layer adapts this
/// to platform-specific Java managers (e.g., <c>IJavaManager</c> in the launcher).
/// </summary>
public interface IJavaRuntimeResolver
{
    /// <summary>
    /// Detects all available Java runtimes.
    /// </summary>
    Task<IReadOnlyList<JavaRuntimeInfo>> DetectRuntimesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the best Java runtime for the given requirement.
    /// </summary>
    /// <param name="minimumMajor">Minimum Java major version.</param>
    /// <param name="maximumMajor">Maximum Java major version.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The selected runtime, or null if none matches.</returns>
    Task<JavaRuntimeInfo?> ResolveAsync(int? minimumMajor, int? maximumMajor, CancellationToken cancellationToken = default);

    /// <summary>
    /// Provisions a runtime from Adoptium (Temurin) and registers it.
    /// Bytes are checksum-verified before install; a failure returns null
    /// and never leaves a half-installed JDK behind.
    /// </summary>
    /// <param name="major">The Java major version to provision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The provisioned runtime, or null when provisioning is disabled or fails.</returns>
    Task<JavaRuntimeInfo?> ProvisionAsync(int major, CancellationToken cancellationToken = default);
}

/// <summary>
/// Information about a Java runtime.
/// </summary>
public sealed record JavaRuntimeInfo
{
    /// <summary>Unique identifier for the runtime.</summary>
    public required string Id { get; init; }

    /// <summary>Path to the Java executable.</summary>
    public required string ExecutablePath { get; init; }

    /// <summary>Java major version (8, 17, 21, etc.).</summary>
    public required int MajorVersion { get; init; }

    /// <summary>Full version string.</summary>
    public string? VersionString { get; init; }
}
