using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

/// <summary>
/// Duplicar, renomear e excluir instancias: arvore copiada sem locks/.rn,
/// manifest novo e valido, IDs unicos, recusa de instancia rodando, caminho
/// seguro e rollback do staging quando a copia falha no meio.
/// </summary>
public sealed class InstanceLifecycleTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Duplicate_copia_arvore_sem_locks_nem_rn_e_gera_manifest_novo()
    {
        await SeedAsync("alpha", "Meu Pack");
        _workspace.WriteInstanceFile("alpha", InstanceLayout.LockFileName, "{}");
        _workspace.WriteInstanceFile("alpha", InstanceLockFile.LaunchReservationFileName, "{}");
        _workspace.WriteInstanceFile("alpha", InstanceLayout.ManifestFileName + ".tmp", "lixo");

        var service = CreateService();

        var copy = await service.DuplicateAsync("alpha", "Cópia do Pack", TestToken);

        copy.InstanceId.Should().Be("copia-do-pack");
        copy.InstanceName.Should().Be("Cópia do Pack");
        copy.LastVerifiedAt.Should().BeNull();
        copy.ContentHash.Should().NotBeNullOrEmpty();
        _workspace.Manifests.VerifyContentHash(copy).Should().BeTrue();

        _workspace.ReadInstanceFile(copy.InstanceId, ".minecraft/mods/cool.jar").Should().Be("conteudo");
        _workspace.ReadInstanceFile(copy.InstanceId, ".minecraft/config/options.txt").Should().Be("opcoes");

        var destination = _workspace.Paths.GetInstanceDirectory(copy.InstanceId);
        File.Exists(InstanceLayout.GetLockPath(destination)).Should().BeFalse("lock descreve a JVM da origem");
        File.Exists(InstanceLockFile.GetLaunchReservationPath(destination)).Should().BeFalse();
        File.Exists(InstanceLayout.GetManifestPath(destination) + ".tmp").Should().BeFalse();
        _workspace.FileSystem.DirectoryExists(InstanceLayout.GetInternalDirectory(destination))
            .Should().BeFalse(".rn e estado interno recriavel, nao conteudo do jogo");

        File.Exists(InstanceLayout.GetLockPath(_workspace.Paths.GetInstanceDirectory("alpha")))
            .Should().BeTrue("a origem nao pode ser alterada pela copia");
        (await _workspace.Store.ListAsync(TestToken)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Duplicate_sem_nome_usa_sufixo_copia_e_nao_repete_id()
    {
        await SeedAsync("alpha", "Meu Pack");
        var service = CreateService();

        var first = await service.DuplicateAsync("alpha", null, TestToken);
        var second = await service.DuplicateAsync("alpha", null, TestToken);
        var third = await service.DuplicateAsync("alpha", null, TestToken);

        first.InstanceName.Should().Be("Meu Pack (cópia)");
        first.InstanceId.Should().Be("meu-pack-copia");
        second.InstanceId.Should().Be("meu-pack-copia-2");
        third.InstanceId.Should().Be("meu-pack-copia-3");
        new[] { first.InstanceId, second.InstanceId, third.InstanceId }.Should().OnlyHaveUniqueItems();
        (await _workspace.Store.ListAsync(TestToken)).Should().HaveCount(4);
    }

    [Fact]
    public async Task Duplicate_trunca_id_para_o_limite_da_regra()
    {
        await SeedAsync("alpha", "Meu Pack");
        var service = CreateService();

        var copy = await service.DuplicateAsync("alpha", new string('a', InstanceLifecycleService.MaxInstanceNameLength), TestToken);

        InstanceIdRule.IsValid(copy.InstanceId).Should().BeTrue();
        copy.InstanceId.Length.Should().BeLessThanOrEqualTo(InstanceIdRule.MaxLength);
        copy.InstanceName.Length.Should().Be(InstanceLifecycleService.MaxInstanceNameLength);
    }

    [Fact]
    public async Task Duplicate_recusa_origem_inexistente_e_nome_vazio()
    {
        var service = CreateService();

        var missing = () => service.DuplicateAsync("nao-existe", null, TestToken);
        (await missing.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.NotFound);

        await SeedAsync("alpha", "Meu Pack");

        var empty = () => service.DuplicateAsync("alpha", "   ", TestToken);
        (await empty.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.ValidationError);

        _workspace.FileSystem.DirectoryExists(_workspace.Paths.GetInstanceDirectory("nao-existe"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Duplicate_falha_no_meio_apaga_staging_e_preserva_origem()
    {
        await SeedAsync("alpha", "Meu Pack");
        _workspace.WriteInstanceFile("alpha", ".minecraft/mods/boom.jar", "conteudo");

        var service = new InstanceLifecycleService(
            _workspace.Store,
            new FailingCopyFileSystem(_workspace.FileSystem, "boom.jar"));

        var act = () => service.DuplicateAsync("alpha", "Copia Quebrada", TestToken);
        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.IoError);

        _workspace.FileSystem.DirectoryExists(_workspace.Paths.GetInstanceDirectory("copia-quebrada"))
            .Should().BeFalse("a copia so aparece depois do move atomico do staging");
        var staging = Path.Combine(_workspace.Paths.InstancesDirectory, InstanceLayout.StagingDirectoryName);
        _workspace.FileSystem.EnumerateDirectories(staging).Should().BeEmpty("staging parcial precisa ser descartado");
        _workspace.InstanceFileExists("alpha", ".minecraft/mods/boom.jar").Should().BeTrue();
        _workspace.FileSystem.FileExists(InstanceLayout.GetManifestPath(_workspace.Paths.GetInstanceDirectory("alpha")))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Rename_atualiza_nome_e_mantem_id_pasta_e_arquivos()
    {
        await SeedAsync("alpha", "Meu Pack");
        var service = CreateService();

        var renamed = await service.RenameAsync("alpha", "  Pack Renomeado  ", TestToken);

        renamed.InstanceId.Should().Be("alpha");
        renamed.InstanceName.Should().Be("Pack Renomeado");
        var stored = await _workspace.Store.GetRequiredAsync("alpha", TestToken);
        stored.InstanceName.Should().Be("Pack Renomeado");
        stored.ContentHash.Should().Be(renamed.ContentHash);
        _workspace.InstanceFileExists("alpha", ".minecraft/mods/cool.jar").Should().BeTrue();
        _workspace.FileSystem.DirectoryExists(_workspace.Paths.GetInstanceDirectory("pack-renomeado"))
            .Should().BeFalse("renomear nao move a pasta");
    }

    [Fact]
    public async Task Rename_recusa_nome_vazio_longo_e_instancia_inexistente()
    {
        await SeedAsync("alpha", "Meu Pack");
        var service = CreateService();

        var empty = () => service.RenameAsync("alpha", " ", TestToken);
        (await empty.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.ValidationError);

        var tooLong = () => service.RenameAsync(
            "alpha",
            new string('x', InstanceLifecycleService.MaxInstanceNameLength + 1),
            TestToken);
        (await tooLong.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.ValidationError);

        var missing = () => service.RenameAsync("nao-existe", "Nome", TestToken);
        (await missing.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.NotFound);

        (await _workspace.Store.GetRequiredAsync("alpha", TestToken))
            .InstanceName.Should().Be("Meu Pack");
    }

    [Fact]
    public async Task Delete_remove_pasta_e_e_idempotente()
    {
        await SeedAsync("alpha", "Meu Pack");
        var service = CreateService();
        var directory = _workspace.Paths.GetInstanceDirectory("alpha");

        await service.DeleteAsync("alpha", TestToken);

        _workspace.FileSystem.DirectoryExists(directory).Should().BeFalse();
        (await _workspace.Store.ListAsync(TestToken)).Should().BeEmpty();

        await service.DeleteAsync("alpha", TestToken);
    }

    [Fact]
    public async Task Delete_recusa_instancia_rodando()
    {
        await SeedAsync("alpha", "Meu Pack");
        var directory = _workspace.Paths.GetInstanceDirectory("alpha");

        var running = CreateService(new StubRuntimeProbe(isRunning: true));
        var act = () => running.DeleteAsync("alpha", TestToken);
        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.InvalidState);
        _workspace.FileSystem.DirectoryExists(directory).Should().BeTrue();

        var stopped = CreateService(new StubRuntimeProbe(isRunning: false));
        await stopped.DeleteAsync("alpha", TestToken);
        _workspace.FileSystem.DirectoryExists(directory).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_recusa_quando_lock_existe_sem_probe_de_runtime()
    {
        await SeedAsync("alpha", "Meu Pack");
        _workspace.WriteInstanceFile("alpha", InstanceLayout.LockFileName, "{}");

        var service = CreateService();
        var act = () => service.DeleteAsync("alpha", TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.InvalidState);
        _workspace.FileSystem.DirectoryExists(_workspace.Paths.GetInstanceDirectory("alpha"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Delete_recusa_reserva_de_lancamento_recente_e_ignora_velha()
    {
        await SeedAsync("alpha", "Meu Pack");
        _workspace.WriteInstanceFile("alpha", InstanceLockFile.LaunchReservationFileName, "{}");
        var reservation = InstanceLockFile.GetLaunchReservationPath(
            _workspace.Paths.GetInstanceDirectory("alpha"));

        var service = CreateService();
        var fresh = () => service.DeleteAsync("alpha", TestToken);
        (await fresh.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.InvalidState);

        _workspace.FileSystem.SetLastWriteTimeUtc(
            reservation,
            DateTimeOffset.UtcNow - InstanceLockFile.LaunchReservationLifetime - TimeSpan.FromMinutes(1));

        await service.DeleteAsync("alpha", TestToken);
        _workspace.FileSystem.DirectoryExists(_workspace.Paths.GetInstanceDirectory("alpha"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Delete_recusa_pasta_que_e_link_simbolico()
    {
        var outside = Directory.CreateTempSubdirectory("rdvex-outside-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(outside, "importante.txt"), "nao apagar");
            var instances = _workspace.Paths.InstancesDirectory;
            Directory.CreateDirectory(instances);
            Directory.CreateSymbolicLink(Path.Combine(instances, "link"), outside);

            var service = CreateService();
            var act = () => service.DeleteAsync("link", TestToken);

            (await act.Should().ThrowAsync<LauncherException>())
                .Where(exception => exception.Code == LauncherErrorCode.InvalidState);
            File.Exists(Path.Combine(outside, "importante.txt")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    private InstanceLifecycleService CreateService(IInstanceRuntimeProbe? runtime = null) =>
        new(_workspace.Store, _workspace.FileSystem, runtime);

    private async Task SeedAsync(string instanceId, string name)
    {
        var directory = _workspace.Paths.GetInstanceDirectory(instanceId);
        _workspace.FileSystem.CreateDirectory(directory);
        _workspace.WriteInstanceFile(instanceId, ".minecraft/mods/cool.jar", "conteudo");
        _workspace.WriteInstanceFile(instanceId, ".minecraft/config/options.txt", "opcoes");
        _workspace.WriteInstanceFile(instanceId, ".rn/journal.json", "{}");

        var manifest = TestData
            .Manifest(instanceId, TestData.LocalFile(".minecraft/mods/cool.jar", "conteudo"))
            with { InstanceName = name };

        await _workspace.Store.SaveAsync(directory, manifest, TestToken);
    }

    private sealed class StubRuntimeProbe(bool isRunning) : IInstanceRuntimeProbe
    {
        public Task<InstanceRuntimeStatus> GetStatusAsync(
            string instanceId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new InstanceRuntimeStatus
            {
                InstanceId = instanceId,
                IsRunning = isRunning,
            });
    }

    /// <summary>Falha a copia de um arquivo especifico para provar o rollback do staging.</summary>
    private sealed class FailingCopyFileSystem(IFileSystem inner, string failingFileName) : IFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void DeleteDirectory(string path, bool recursive) => inner.DeleteDirectory(path, recursive);

        public void MoveFile(string source, string destination, bool overwrite) =>
            inner.MoveFile(source, destination, overwrite);

        public void MoveDirectory(string source, string destination) =>
            inner.MoveDirectory(source, destination);

        public void CopyFile(string source, string destination, bool overwrite)
        {
            if (Path.GetFileName(source).Equals(failingFileName, StringComparison.Ordinal))
            {
                throw new IOException("falha simulada de copia");
            }

            inner.CopyFile(source, destination, overwrite);
        }

        public long GetFileLength(string path) => inner.GetFileLength(path);

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recursive) =>
            inner.EnumerateFiles(directory, searchPattern, recursive);

        public IReadOnlyList<string> EnumerateDirectories(string directory) =>
            inner.EnumerateDirectories(directory);

        public Stream OpenRead(string path) => inner.OpenRead(path);

        public Stream OpenCreate(string path) => inner.OpenCreate(path);

        public Stream OpenAppend(string path) => inner.OpenAppend(path);

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken) =>
            inner.ReadAllTextAsync(path, cancellationToken);

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken) =>
            inner.WriteAllTextAsync(path, contents, cancellationToken);

        public void FlushToDisk(Stream stream) => inner.FlushToDisk(stream);

        public void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp) =>
            inner.SetLastWriteTimeUtc(path, timestamp);

        public DateTimeOffset GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);
    }
}
