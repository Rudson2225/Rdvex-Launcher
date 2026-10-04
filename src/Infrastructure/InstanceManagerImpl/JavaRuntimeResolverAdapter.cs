using RedeNerd.Application.Instances;

namespace RedeNerd.Infrastructure.InstanceManagerImpl;

/// <summary>
/// Adapts <see cref="IJavaRuntimeResolver"/> to a platform-specific Java manager.
/// The launcher registers this adapter to connect the backend's launch service
/// to the platform's Java detection.
/// </summary>
public sealed class JavaRuntimeResolverAdapter : IJavaRuntimeResolver
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<JavaRuntimeInfo>>> _detectFunc;
    private readonly Func<int?, int?, CancellationToken, Task<JavaRuntimeInfo?>> _resolveFunc;
    private readonly Func<int, CancellationToken, Task<JavaRuntimeInfo?>> _provisionFunc;

    public JavaRuntimeResolverAdapter(
        Func<CancellationToken, Task<IReadOnlyList<JavaRuntimeInfo>>> detectFunc,
        Func<int?, int?, CancellationToken, Task<JavaRuntimeInfo?>> resolveFunc,
        Func<int, CancellationToken, Task<JavaRuntimeInfo?>>? provisionFunc = null)
    {
        _detectFunc = detectFunc ?? throw new ArgumentNullException(nameof(detectFunc));
        _resolveFunc = resolveFunc ?? throw new ArgumentNullException(nameof(resolveFunc));
        _provisionFunc = provisionFunc ?? ((_, _) => Task.FromResult<JavaRuntimeInfo?>(null));
    }

    public Task<IReadOnlyList<JavaRuntimeInfo>> DetectRuntimesAsync(CancellationToken cancellationToken = default)
    {
        return _detectFunc(cancellationToken);
    }

    public Task<JavaRuntimeInfo?> ResolveAsync(int? minimumMajor, int? maximumMajor, CancellationToken cancellationToken = default)
    {
        return _resolveFunc(minimumMajor, maximumMajor, cancellationToken);
    }

    public Task<JavaRuntimeInfo?> ProvisionAsync(int major, CancellationToken cancellationToken = default)
    {
        return _provisionFunc(major, cancellationToken);
    }
}
