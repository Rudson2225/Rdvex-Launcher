namespace RedeNerd.Infrastructure.Providers;

/// <summary>
/// Settings for one provider inside <see cref="ProviderOptions.Entries"/>.
///
/// Every value has a default that works, so an entry can be as small as an empty
/// object: a provider added to configuration is usable before anyone has tuned it.
/// </summary>
public sealed class ProviderEntryOptions
{
    /// <summary>Whether this provider starts up on. Defaults to on.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Name shown in the interface. Empty means the provider's own name is used.
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Requests per minute allowed. Null leaves the decision to the provider's own
    /// rate limiter, which is where per-credential limits belong.
    /// </summary>
    public int? RequestsPerMinute { get; set; }

    /// <summary>Per-request timeout in seconds. Null uses the shared default.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>How long a provider response may be reused before it is re-fetched.</summary>
    public int CacheTtlSeconds { get; set; } = 300;
}