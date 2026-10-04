using RedeNerd.Domain.Modpacks;

namespace RedeNerd.ProviderContractTests;

/// <summary>
/// Runs <see cref="ModpackProviderContract"/> against the reference provider so
/// the contract is executed on every build rather than merely compiled.
///
/// Each provider added in a later phase gets an equivalent class here (or in its
/// own provider test project) inheriting the same contract. A change to the
/// contract that a real provider cannot satisfy is a deliberate, visible break —
/// not something discovered on a user's machine mid-install.
/// </summary>
public sealed class ReferenceProviderContractTests(ITestOutputHelper output) : ModpackProviderContract(output)
{
    protected override IModpackProvider CreateProvider() => new ReferenceProvider();

    protected override bool SupportsSearch => true;

    protected override bool SupportsVersions => true;

    protected override bool SupportsDependencies => true;
}
