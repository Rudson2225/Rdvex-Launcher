using FluentAssertions;
using RedeNerd.Launcher.Core.Application.Instances;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Tests.Support;

namespace RedeNerd.Launcher.Core.Tests.Instances;

/// <summary>
/// O journal de commit e a pecinha que segura a promessa "erro no meio nao deixa
/// disco pela metade". Testado direto porque o caminho de falha no meio do
/// commit nao e acessivel pelos servicos sem congelar o disco naquele instante.
/// </summary>
public sealed class InstanceCommitTests : IDisposable
{
    private const string RelativePath = ".minecraft/mods/b.jar";

    private readonly TestWorkspace _workspace = new();

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Place_troca_o_arquivo_e_Rollback_devolve_o_original()
    {
        var instanceDirectory = CreateInstance("meu-pack", oldContent: "original");
        var staging = CreateStaging(newContent: "novo");

        var commit = new InstanceCommit(_workspace.FileSystem, instanceDirectory);
        commit.Place(RelativePath, staging);

        ReadLive(instanceDirectory).Should().Be("novo");
        commit.PendingMoveCount.Should().Be(2); // estacionou o antigo, colocou o novo

        commit.Rollback();

        ReadLive(instanceDirectory).Should().Be("original");
        commit.PendingMoveCount.Should().Be(0);
    }

    [Fact]
    public void Rollback_desfaz_na_ordem_inversa_um_lote_inteiro()
    {
        var instanceDirectory = CreateInstance("meu-pack", oldContent: "original-a");
        var staging = CreateStaging(newContent: "novo-a");

        // Segundo arquivo: outro par de renames para o mesmo rollback dir.
        var relativeSecond = ".minecraft/config/segundo.cfg";
        Directory.CreateDirectory(Path.Combine(staging, ".minecraft", "config"));
        File.WriteAllText(Path.Combine(staging, ".minecraft", "config", "segundo.cfg"), "novo-b");
        Directory.CreateDirectory(Path.Combine(instanceDirectory, ".minecraft", "config"));
        File.WriteAllText(Path.Combine(instanceDirectory, ".minecraft", "config", "segundo.cfg"), "original-b");

        var commit = new InstanceCommit(_workspace.FileSystem, instanceDirectory);
        commit.Place(RelativePath, staging);
        commit.Place(relativeSecond, staging);

        ReadLive(instanceDirectory).Should().Be("novo-a");
        ReadLiveFile(instanceDirectory, relativeSecond).Should().Be("novo-b");

        commit.Rollback();

        ReadLive(instanceDirectory).Should().Be("original-a");
        ReadLiveFile(instanceDirectory, relativeSecond).Should().Be("original-b");
    }

    [Fact]
    public void Park_sem_arquivo_vivo_e_noop_e_Place_sem_staged_e_erro_tipado()
    {
        var instanceDirectory = CreateInstance("meu-pack", oldContent: "original");
        var staging = CreateStaging(newContent: "novo");

        var commit = new InstanceCommit(_workspace.FileSystem, instanceDirectory);
        commit.Park(".minecraft/mods/nao-existe.jar");
        commit.PendingMoveCount.Should().Be(0);

        var act = () => commit.Place(".minecraft/mods/fantasma.jar", staging);

        act.Should().Throw<LauncherException>()
            .Where(exception => exception.Code == LauncherErrorCode.FileMissing);
    }

    [Fact]
    public void Cleanup_remove_a_lixeira_de_rollback_sem_tocar_no_vivo()
    {
        var instanceDirectory = CreateInstance("meu-pack", oldContent: "original");
        var staging = CreateStaging(newContent: "novo");

        var commit = new InstanceCommit(_workspace.FileSystem, instanceDirectory);
        commit.Place(RelativePath, staging);
        commit.Cleanup();

        ReadLive(instanceDirectory).Should().Be("novo");
        Directory
            .Exists(Path.Combine(instanceDirectory, ".rn", "rollback"))
            .Should().BeFalse();
    }

    private string CreateInstance(string instanceId, string oldContent)
    {
        var instanceDirectory = _workspace.Paths.GetInstanceDirectory(instanceId);
        Directory.CreateDirectory(Path.Combine(instanceDirectory, ".minecraft", "mods"));
        File.WriteAllText(Path.Combine(instanceDirectory, ".minecraft", "mods", "b.jar"), oldContent);
        return instanceDirectory;
    }

    private string CreateStaging(string newContent)
    {
        var staging = Path.Combine(_workspace.Root, "staging-under-test");
        Directory.CreateDirectory(Path.Combine(staging, ".minecraft", "mods"));
        File.WriteAllText(Path.Combine(staging, ".minecraft", "mods", "b.jar"), newContent);
        return staging;
    }

    private static string ReadLive(string instanceDirectory) =>
        ReadLiveFile(instanceDirectory, RelativePath);

    private static string ReadLiveFile(string instanceDirectory, string relativePath) =>
        File.ReadAllText(Path.Combine(instanceDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
}
