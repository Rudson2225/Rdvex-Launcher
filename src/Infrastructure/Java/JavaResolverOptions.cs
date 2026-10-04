namespace RedeNerd.Infrastructure.Java;

/// <summary>
/// How the Java resolver looks for runtimes, and whether it may fetch one.
///
/// The API URL is an option rather than a constant so a mirror or a pinned internal
/// endpoint can be pointed at without a rebuild — provisioning is the one place in the
/// launcher where the network destination is not the provider's.
/// </summary>
public sealed class JavaResolverOptions
{
    public static readonly string SectionName = "JavaResolver";

    public string AdoptiumApiUrl { get; set; } = "https://api.adoptium.net";

    /// <summary>
    /// Whether a runtime may be downloaded when none is installed. Off means detection
    /// only, and an install fails on a missing runtime instead of silently pulling one.
    /// </summary>
    public bool EnableAdoptiumProvisioning { get; set; } = true;

    /// <summary>Root a provisioned runtime is unpacked into.</summary>
    public string InstallDirectory { get; set; } = "/opt/java";

    /// <summary>How long a provisioning request may take before it is abandoned.</summary>
    public TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Directories searched for an already-installed runtime, in order. The list is a
    /// fixed set of distribution conventions rather than a scan of the filesystem, so
    /// detection cannot be steered by whatever happens to be on an unrelated mount.
    /// </summary>
    public List<string> SearchPaths { get; set; } =
    [
        "/usr/lib/jvm",
        "/usr/java",
        "/opt/java",
        "/usr/local/java",
    ];

    /// <summary>
    /// Whether <c>JAVA_HOME</c> and <c>PATH</c> are consulted ahead of the search paths.
    /// </summary>
    public bool ProbeEnvironment { get; set; } = true;
}