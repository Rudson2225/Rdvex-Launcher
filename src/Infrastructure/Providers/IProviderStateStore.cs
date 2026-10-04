namespace RedeNerd.Infrastructure.Providers;

/// <summary>
/// Whether a provider is switched on, as an admin decision rather than a deployment one.
///
/// This is separate from <c>ProviderOptions.Enabled</c>, which is configuration: a
/// toggle here has to be visible to every instance of a running API, so it is persisted
/// and read through a cache rather than baked into a settings file.
/// </summary>
public interface IProviderStateStore
{
    /// <summary>
    /// Whether a provider is on. A provider this build has never heard of counts as on:
    /// it is seeded at startup, so a missing row means "unknown", not "switched off".
    /// </summary>
    /// <param name="providerId">The provider's configuration id.</param>
    /// <returns>True when the provider should be used.</returns>
    bool IsEnabled(string providerId);

    /// <summary>
    /// Re-reads the persisted flags, so a toggle made elsewhere is picked up.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Turns a provider on or off and records who did it.
    /// </summary>
    /// <param name="providerId">The provider's configuration id.</param>
    /// <param name="enabled">The state to record.</param>
    /// <param name="changedByUserId">The admin who changed it, or null when not attributable.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SetEnabledAsync(string providerId, bool enabled, Guid? changedByUserId, CancellationToken cancellationToken = default);
}