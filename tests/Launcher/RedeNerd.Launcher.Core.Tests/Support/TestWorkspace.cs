using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Application.Instances;
using RedeNerd.Launcher.Core.Application.Manifests;
using RedeNerd.Launcher.Core.Domain.Events;
using RedeNerd.Launcher.Core.Infrastructure.Events;
using RedeNerd.Launcher.Core.Infrastructure.FileSystem;
using RedeNerd.Launcher.Core.Infrastructure.Hashing;
using RedeNerd.Launcher.Core.Infrastructure.Paths;

namespace RedeNerd.Launcher.Core.Tests.Support;

/// <summary>
/// Mundo de teste real: diretorio temporario, sistema de arquivos de verdade e
/// a mesma arvore de servicos que o <c>LauncherCore</c> monta.
///
/// <para>
/// Disco de verdade e deliberado. O truque mais perigoso do Core e o caminho
/// (staging → commit → rollback, caminho relativo com <c>/</c>), e um sistema
/// de arquivos em memoria esconderia exatamente a classe de bug que importa —
/// separador trocado, rename recusado, arquivo aberto. Cada teste limpa o seu
/// temp no fim.
/// </para>
/// </summary>
internal sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Directory.CreateTempSubdirectory("rede-nerd-core-").FullName;
        FileSystem = new SystemFileSystem();
        Paths = new DefaultPathProvider(new StubPlatform(Root), Root);
        Hash = new StreamingHashVerifier(FileSystem);
        Manifests = new ManifestService();
        Events = new LauncherEventBus();
        Downloads = new FakeDownloadManager(FileSystem);
        Store = new InstanceStore(Paths, FileSystem, Manifests);
        Verifier = new InstanceVerifier(Store, FileSystem, Hash, Events);
        Installer = new InstanceInstaller(Paths, FileSystem, Downloads, Hash, Store, Manifests, Events);
        Updater = new InstanceUpdater(FileSystem, Downloads, Hash, Store, Manifests, Events);
        Repairer = new InstanceRepairer(FileSystem, Downloads, Hash, Store, Verifier, Events);
    }

    public string Root { get; }

    public IFileSystem FileSystem { get; }

    public IPathProvider Paths { get; }

    public IHashVerifier Hash { get; }

    public ManifestService Manifests { get; }

    public ILauncherEventBus Events { get; }

    public FakeDownloadManager Downloads { get; }

    public InstanceStore Store { get; }

    public InstanceVerifier Verifier { get; }

    public InstanceInstaller Installer { get; }

    public InstanceUpdater Updater { get; }

    public InstanceRepairer Repairer { get; }

    /// <summary>Registra o conteudo disponivel no "servidor" de teste.</summary>
    public void Serve(string url, string content) => Downloads.Files[url] = content;

    public string InstanceFile(string instanceId, string relativePath) =>
        Path.Combine(Paths.GetInstanceDirectory(instanceId), relativePath.Replace('/', Path.DirectorySeparatorChar));

    public bool InstanceFileExists(string instanceId, string relativePath) =>
        FileSystem.FileExists(InstanceFile(instanceId, relativePath));

    public string ReadInstanceFile(string instanceId, string relativePath) =>
        File.ReadAllText(InstanceFile(instanceId, relativePath));

    /// <summary>Escreve direto no disco, sem passar pelo Core: simula o mundo antes da operacao.</summary>
    public void WriteInstanceFile(string instanceId, string relativePath, string content)
    {
        var fullPath = InstanceFile(instanceId, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Temp que o SO ainda segura nao e motivo para reprovar o teste.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
