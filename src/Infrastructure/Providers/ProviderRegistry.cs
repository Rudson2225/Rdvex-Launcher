using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using RedeNerd.Application.Providers;
using RedeNerd.Domain.Modpacks;

namespace RedeNerd.Infrastructure.Providers;

/// <summary>
/// The providers available to this process, resolved once from configuration.
///
/// Registration is by id and the id is validated: it is a configuration key and a cache
/// key at the same time, so two providers minting the same one would have to be caught
/// here — after that, every lookup in the system agrees on which provider it meant.
/// </summary>
public sealed class ProviderRegistry : IModpackProviderRegistry
{
    /// <summary>
    /// Stands in when no state store is wired. Reports every provider as on and accepts
    /// writes without persisting them, so a host that has not configured persistence
    /// still resolves the registry instead of failing to build it.
    /// </summary>
    private sealed class NullProviderStateStore : IProviderStateStore
    {
        public static NullProviderStateStore Instance { get; } = new();

        public bool IsEnabled(string providerId) => true;

        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetEnabledAsync(string providerId, bool enabled, Guid? changedByUserId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<string, IModpackProvider> _byId = new(StringComparer.OrdinalIgnoreCase);

    private readonly IOptions<ProviderOptions> options;

    private readonly IProviderStateStore stateStore;

    public ProviderRegistry(
        IEnumerable<IModpackProvider> providers,
        IOptions<ProviderOptions> options,
        IProviderStateStore stateStore)
    {
        ArgumentNullException.ThrowIfNull(providers, nameof(providers));
        this.stateStore = stateStore;
        this.options = options;

        foreach (var provider in providers)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id, nameof(provider.Id));
            if (!_byId.TryAdd(provider.Id, provider))
            {
                throw new InvalidOperationException(
                    $"Dois providers declararam o id '{provider.Id}'. Os ids são chaves de configuração e de cache; devem ser únicos.");
            }
        }
    }

    public ProviderRegistry(IEnumerable<IModpackProvider> providers, IOptions<ProviderOptions> options)
        : this(providers, options, NullProviderStateStore.Instance)
    {
    }

    public IReadOnlyList<IModpackProvider> GetAll() => _byId.Values.ToArray();

    public IReadOnlyList<IModpackProvider> GetEnabled()
    {
        var configured = options.Value.Enabled;
        return _byId.Values
            .Where(p => configured.Contains(p.Id, StringComparer.OrdinalIgnoreCase))
            .Where(p => stateStore.IsEnabled(p.Id))
            .ToArray();
    }

    public bool TryGet(string providerId, out IModpackProvider provider) =>
        _byId.TryGetValue(providerId, out provider!);

    /// <summary>
    /// Describes every registered provider without calling it. A health endpoint that
    /// probed would turn a dashboard into a load test against every provider at once.
    /// </summary>
    public async Task<IReadOnlyList<ProviderHealth>> GetHealthAsync(CancellationToken cancellationToken)
    {
        var results = new List<ProviderHealth>();
        foreach (var provider in _byId.Values)
        {
            results.Add(await DescribeAsync(provider, probe: false, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<ProviderHealth> ProbeAsync(string providerId, CancellationToken cancellationToken)
    {
        if (!TryGet(providerId, out var provider))
        {
            return new ProviderHealth
            {
                ProviderId = providerId,
                Status = ProviderHealthStatus.NotConfigured,
                Enabled = false,
                Message = "Provider não configurado nesta instalação.",
            };
        }

        return await DescribeAsync(provider, probe: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ProviderHealth> DescribeAsync(IModpackProvider provider, bool probe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider, nameof(provider));

        var configurationEnabled = options.Value.Enabled.Contains(provider.Id, StringComparer.OrdinalIgnoreCase);
        var persistedDisabled = !stateStore.IsEnabled(provider.Id);

        // Configuration is checked before persisted state: a provider the deployment
        // never wired up is reported the same way whether or not an admin touched it,
        // and the message has to name the reason that is actually in force.
        if (!configurationEnabled)
        {
            return new ProviderHealth
            {
                ProviderId = provider.Id,
                DisplayName = provider.DisplayName,
                Status = ProviderHealthStatus.Disabled,
                Enabled = false,
                Message = "Desativado na configuração.",
                Capabilities = provider.Capabilities,
            };
        }

        if (persistedDisabled)
        {
            return new ProviderHealth
            {
                ProviderId = provider.Id,
                DisplayName = provider.DisplayName,
                Status = ProviderHealthStatus.Disabled,
                Enabled = false,
                Message = "Desativado no painel administrativo.",
                Capabilities = provider.Capabilities,
            };
        }

        if (!probe)
        {
            return new ProviderHealth
            {
                ProviderId = provider.Id,
                DisplayName = provider.DisplayName,
                Status = ProviderHealthStatus.Healthy,
                Enabled = true,
                Capabilities = provider.Capabilities,
            };
        }

        var started = DateTimeOffset.UtcNow;
        try
        {
            var result = await provider
                .SearchAsync(ModpackSearchRequest.Create(null, 0, 1), cancellationToken)
                .ConfigureAwait(false);

            return new ProviderHealth
            {
                ProviderId = provider.Id,
                DisplayName = provider.DisplayName,
                Status = ProviderHealthStatus.Healthy,
                Enabled = true,
                Latency = DateTimeOffset.UtcNow - started,
                LastCheckedAt = DateTimeOffset.UtcNow,
                LastSuccessAt = DateTimeOffset.UtcNow,
                Capabilities = provider.Capabilities,
                // The comparison is a tautology and was one in the original: reaching
                // this line at all means the call returned, which is what "Conexão OK."
                // reports. Kept because it is in the IL, not because it decides anything.
                Message = result.Items.Count >= 0 ? "Conexão OK." : null,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProviderHealth
            {
                ProviderId = provider.Id,
                DisplayName = provider.DisplayName,
                Status = ProviderHealthStatus.Unavailable,
                Enabled = true,
                Latency = DateTimeOffset.UtcNow - started,
                LastCheckedAt = DateTimeOffset.UtcNow,
                Message = ex.Message,
                Capabilities = provider.Capabilities,
            };
        }
    }
}