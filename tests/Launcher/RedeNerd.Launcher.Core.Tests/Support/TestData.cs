using System.Security.Cryptography;
using System.Text;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Core.Tests.Support;

/// <summary>
/// Constroi manifests que passam na validacao dura do Core (caminho canonico,
/// hash presente, tamanho coerente) sem espalhar SHA-256 manual nos testes.
/// </summary>
internal static class TestData
{
    public static string Sha256Hex(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    /// <summary>Arquivo com origem remota — o caso que install/update/repair conseguem baixar.</summary>
    public static ManifestFileEntry RemoteFile(string path, string content, string? url = null) =>
        new()
        {
            Path = path,
            Url = url ?? $"https://cdn.test/{path.Replace('\\', '/')}",
            Size = Encoding.UTF8.GetByteCount(content),
            Sha256 = Sha256Hex(content),
        };

    /// <summary>Arquivo que so existe localmente (fornecido pelo usuario): sem URL, reparo nao tem de onde baixar.</summary>
    public static ManifestFileEntry LocalFile(string path, string content, bool isRequired = true) =>
        new()
        {
            Path = path,
            Size = Encoding.UTF8.GetByteCount(content),
            Sha256 = Sha256Hex(content),
            IsRequired = isRequired,
        };

    public static LauncherManifest Manifest(string instanceId, params ManifestFileEntry[] files) =>
        new()
        {
            InstanceId = instanceId,
            InstanceName = "Instancia de teste",
            MinecraftVersion = "1.20.1",
            Loader = "fabric",
            LoaderVersion = "0.15.11",
            Files = files,
        };
}
