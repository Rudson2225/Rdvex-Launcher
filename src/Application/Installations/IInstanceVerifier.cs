using RedeNerd.Domain.Installations;

namespace RedeNerd.Application.Installations;

/// <summary>
/// Checks what an instance actually has on disk against what its manifest claims.
///
/// Separate from the manager that writes the tree, because the interesting direction is
/// the one nobody called: a report says which files are missing or corrupt, and
/// repairing is a decision made from that report, not a side effect of installing.
/// </summary>
public interface IInstanceVerifier
{
    /// <summary>
    /// Verifies an instance against its manifest.
    /// </summary>
    /// <param name="instanceId">The instance to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A report listing every missing, corrupt, unexpected or unreadable file.</returns>
    Task<InstanceVerificationReport> VerifyAsync(string instanceId, CancellationToken cancellationToken = default);
}