using RedeNerd.Launcher.Core.Abstractions;

namespace RedeNerd.Launcher.Core.Tests.Support;

/// <summary>
/// Plataforma de mentira: suficiente para o <c>DefaultPathProvider</c> existir.
/// Teste nenhum depende do SO real — se um testar, ele esta testando o SO.
/// </summary>
internal sealed class StubPlatform(string root) : IPlatform
{
    public OperatingSystemKind OperatingSystem => OperatingSystemKind.Linux;

    public ArchitectureKind Architecture => ArchitectureKind.X64;

    public string? OperatingSystemVersion => "test";

    public bool HasCapability(PlatformCapability capability) => capability != PlatformCapability.None;

    public string GetDirectory(PlatformDirectory directory) =>
        Path.Combine(root, "platform", directory.ToString().ToLowerInvariant());
}
