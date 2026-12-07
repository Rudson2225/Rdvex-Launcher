using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Infrastructure.Instances;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

/// <summary>
/// Mods: listar sem parsear JAR, alternar por rename, recusar arquivo gerenciado
/// pelo manifest, copiar/baixar sem sobrescrever e nunca escrever fora de mods/.
/// </summary>
public sealed class InstanceModsServiceTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Lista_jars_e_disabled_e_ignora_outros_arquivos()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "a.jar");
        WriteMod("alpha", "b.jar.disabled");
        WriteMod("alpha", "notes.txt");
        WriteMod("alpha", "sub/c.jar");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var mods = await service.ListAsync("alpha", TestToken);

        mods.Should().HaveCount(2);
        var enabled = mods.Single(mod => mod.FileName == "a.jar");
        enabled.Name.Should().Be("a.jar");
        enabled.Enabled.Should().BeTrue();
        enabled.Version.Should().BeNull();
        enabled.IsManaged.Should().BeFalse();

        var disabled = mods.Single(mod => mod.FileName == "b.jar.disabled");
        disabled.Name.Should().Be("b.jar");
        disabled.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task Toggle_desabilita_e_habilita_de_volta()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "a.jar");
        using var http = NoHttpClient();
        var service = CreateService(http);

        await service.ToggleAsync("alpha", "a.jar", TestToken);

        File.Exists(ModPath("alpha", "a.jar")).Should().BeFalse();
        File.Exists(ModPath("alpha", "a.jar.disabled")).Should().BeTrue();
        (await service.ListAsync("alpha", TestToken)).Single().Enabled.Should().BeFalse();

        await service.ToggleAsync("alpha", "a.jar.disabled", TestToken);

        File.Exists(ModPath("alpha", "a.jar")).Should().BeTrue();
        File.Exists(ModPath("alpha", "a.jar.disabled")).Should().BeFalse();
    }

    [Fact]
    public async Task Toggle_aceita_nome_logico_de_arquivo_desabilitado()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "a.jar.disabled");
        using var http = NoHttpClient();
        var service = CreateService(http);

        await service.ToggleAsync("alpha", "a.jar", TestToken);

        File.Exists(ModPath("alpha", "a.jar")).Should().BeTrue();
        File.Exists(ModPath("alpha", "a.jar.disabled")).Should().BeFalse();
    }

    [Fact]
    public async Task Toggle_recusa_quando_destino_ja_existe()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "a.jar");
        WriteMod("alpha", "a.jar.disabled");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var act = () => service.ToggleAsync("alpha", "a.jar", TestToken);

        var exception = await act.Should().ThrowAsync<LauncherException>();
        exception.Which.Code.Should().Be(LauncherErrorCode.InvalidState);
        File.Exists(ModPath("alpha", "a.jar")).Should().BeTrue();
        File.Exists(ModPath("alpha", "a.jar.disabled")).Should().BeTrue();
    }

    [Fact]
    public async Task Toggle_e_remove_recusam_mod_gerenciado()
    {
        await SeedAsync("alpha", TestData.LocalFile(".minecraft/mods/managed.jar", "conteudo"));
        WriteMod("alpha", "managed.jar", "conteudo");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var listed = (await service.ListAsync("alpha", TestToken)).Single();
        listed.IsManaged.Should().BeTrue();

        var toggle = () => service.ToggleAsync("alpha", "managed.jar", TestToken);
        (await toggle.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.InvalidState);

        var remove = () => service.RemoveAsync("alpha", "managed.jar", TestToken);
        (await remove.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.InvalidState);

        File.Exists(ModPath("alpha", "managed.jar")).Should().BeTrue();
    }

    [Fact]
    public async Task Mod_gerenciado_desabilitado_continua_sendo_recusado()
    {
        await SeedAsync("alpha", TestData.LocalFile(".minecraft/mods/managed.jar", "conteudo"));
        WriteMod("alpha", "managed.jar.disabled", "conteudo");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var listed = (await service.ListAsync("alpha", TestToken)).Single();
        listed.IsManaged.Should().BeTrue("o manifest declara o .jar mesmo com o arquivo desabilitado");

        var toggle = () => service.ToggleAsync("alpha", "managed.jar.disabled", TestToken);
        (await toggle.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.InvalidState);
    }

    [Fact]
    public async Task Remove_apaga_mod_nao_gerenciado_inclusive_desabilitado()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "a.jar.disabled");
        using var http = NoHttpClient();
        var service = CreateService(http);

        await service.RemoveAsync("alpha", "a.jar", TestToken);

        File.Exists(ModPath("alpha", "a.jar.disabled")).Should().BeFalse();
    }

    [Fact]
    public async Task Remove_arquivo_inexistente_devolve_notfound()
    {
        await SeedAsync("alpha");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var act = () => service.RemoveAsync("alpha", "missing.jar", TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.NotFound);
    }

    [Fact]
    public async Task AddFromFile_copia_com_nome_unico_sem_sobrescrever()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "cool.jar", "antigo");
        var source = await WriteSourceAsync("cool.jar", "novo");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var mod = await service.AddFromFileAsync("alpha", source, TestToken);

        mod.FileName.Should().Be("cool-2.jar");
        mod.Name.Should().Be("cool-2.jar");
        mod.Enabled.Should().BeTrue();
        mod.IsManaged.Should().BeFalse();
        (await File.ReadAllTextAsync(ModPath("alpha", "cool-2.jar"), TestToken)).Should().Be("novo");
        (await File.ReadAllTextAsync(ModPath("alpha", "cool.jar"), TestToken)).Should().Be("antigo");
    }

    [Fact]
    public async Task AddFromFile_desvia_de_jar_desabilitado_com_o_mesmo_nome()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "cool.jar.disabled", "antigo");
        var source = await WriteSourceAsync("cool.jar", "novo");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var mod = await service.AddFromFileAsync("alpha", source, TestToken);

        mod.FileName.Should().Be("cool-2.jar");
        File.Exists(ModPath("alpha", "cool.jar.disabled")).Should().BeTrue();
        (await File.ReadAllTextAsync(ModPath("alpha", "cool-2.jar"), TestToken)).Should().Be("novo");
    }

    [Fact]
    public async Task AddFromFile_recusa_extensao_e_arquivo_inexistente()
    {
        await SeedAsync("alpha");
        var text = await WriteSourceAsync("mod.txt", "nao e jar");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var wrongExtension = () => service.AddFromFileAsync("alpha", text, TestToken);
        (await wrongExtension.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.ValidationError);

        var missing = () => service.AddFromFileAsync(
            "alpha",
            Path.Combine(_workspace.Root, "missing.jar"),
            TestToken);
        (await missing.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.FileMissing);
    }

    [Fact]
    public async Task AddFromUrl_usa_content_disposition_e_user_agent()
    {
        await SeedAsync("alpha");
        using var handler = new StubHttpMessageHandler(_ => JarResponse("bytes-do-mod", "Meu Mod.jar"));
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var mod = await service.AddFromUrlAsync("alpha", "https://cdn.test/download/123", TestToken);

        mod.FileName.Should().Be("Meu Mod.jar");
        mod.Name.Should().Be("Meu Mod.jar");
        mod.Enabled.Should().BeTrue();
        mod.IsManaged.Should().BeFalse();
        (await File.ReadAllTextAsync(ModPath("alpha", "Meu Mod.jar"), TestToken))
            .Should().Be("bytes-do-mod");
        handler.RequestCount.Should().Be(1);
        handler.RequestUris.Should().ContainSingle().Which.Should().Be("https://cdn.test/download/123");
        handler.UserAgents.Should().ContainSingle().Which.Should().Contain("RdvexLauncher");
    }

    [Fact]
    public async Task AddFromUrl_usa_nome_da_url_quando_sem_content_disposition()
    {
        await SeedAsync("alpha");
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("bytes")),
        });
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var mod = await service.AddFromUrlAsync(
            "alpha",
            "https://cdn.test/mods/awesome.jar?token=abc",
            TestToken);

        mod.FileName.Should().Be("awesome.jar");
    }

    [Fact]
    public async Task AddFromUrl_nao_sobrescreve_nome_existente()
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "awesome.jar", "antigo");
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("novo")),
        });
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var mod = await service.AddFromUrlAsync("alpha", "https://cdn.test/mods/awesome.jar", TestToken);

        mod.FileName.Should().Be("awesome-2.jar");
        (await File.ReadAllTextAsync(ModPath("alpha", "awesome.jar"), TestToken)).Should().Be("antigo");
        (await File.ReadAllTextAsync(ModPath("alpha", "awesome-2.jar"), TestToken)).Should().Be("novo");
    }

    [Fact]
    public async Task AddFromUrl_recusa_erro_http_e_nao_deixa_arquivo()
    {
        await SeedAsync("alpha");
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var act = () => service.AddFromUrlAsync("alpha", "https://cdn.test/mods/x.jar", TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.NetworkError);
        Directory.GetFiles(ModsDirectory("alpha")).Should().BeEmpty();
    }

    [Fact]
    public async Task AddFromUrl_recusa_url_que_nao_e_http()
    {
        await SeedAsync("alpha");
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var act = () => service.AddFromUrlAsync("alpha", "file:///tmp/x.jar", TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.ValidationError);
        handler.RequestCount.Should().Be(0);
    }

    [Fact]
    public async Task AddFromUrl_sanitiza_nome_com_path_traversal()
    {
        await SeedAsync("alpha");
        using var handler = new StubHttpMessageHandler(
            _ => JarResponse("bytes", "../../evil.jar"));
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var mod = await service.AddFromUrlAsync("alpha", "https://cdn.test/download", TestToken);

        mod.FileName.Should().Be("evil.jar");
        File.Exists(Path.Combine(_workspace.Root, "evil.jar")).Should().BeFalse();
        File.Exists(ModPath("alpha", "evil.jar")).Should().BeTrue();
    }

    [Fact]
    public async Task AddFromUrl_recusa_conteudo_acima_do_limite()
    {
        await SeedAsync("alpha");
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var content = new ByteArrayContent(Array.Empty<byte>());
            content.Headers.ContentLength = InstanceModsService.MaxDownloadBytes + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var http = new HttpClient(handler);
        var service = CreateService(http);

        var act = () => service.AddFromUrlAsync("alpha", "https://cdn.test/mods/big.jar", TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.ValidationError);
        Directory.GetFiles(ModsDirectory("alpha")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("../escape.jar")]
    [InlineData("sub/a.jar")]
    [InlineData("..")]
    [InlineData("a.txt")]
    [InlineData(" a.jar")]
    public async Task Path_traversal_e_nome_invalido_sao_recusados(string fileName)
    {
        await SeedAsync("alpha");
        WriteMod("alpha", "a.jar");
        using var http = NoHttpClient();
        var service = CreateService(http);

        var toggle = () => service.ToggleAsync("alpha", fileName, TestToken);
        (await toggle.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.ValidationError);

        var remove = () => service.RemoveAsync("alpha", fileName, TestToken);
        (await remove.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.ValidationError);

        File.Exists(Path.Combine(_workspace.Root, "escape.jar")).Should().BeFalse();
    }

    [Fact]
    public async Task Lista_recusa_instancia_inexistente()
    {
        using var http = NoHttpClient();
        var service = CreateService(http);

        var act = () => service.ListAsync("ghost", TestToken);

        (await act.Should().ThrowAsync<LauncherException>())
            .Which.Code.Should().Be(LauncherErrorCode.NotFound);
    }

    private InstanceModsService CreateService(HttpClient http) =>
        new(_workspace.Store, _workspace.FileSystem, http);

    private async Task SeedAsync(string instanceId, params ManifestFileEntry[] files)
    {
        await _workspace.Store.SaveAsync(
            _workspace.Paths.GetInstanceDirectory(instanceId),
            TestData.Manifest(instanceId, files),
            TestToken);
    }

    private void WriteMod(string instanceId, string fileName, string content = "conteudo") =>
        _workspace.WriteInstanceFile(instanceId, $".minecraft/mods/{fileName}", content);

    private string ModPath(string instanceId, string fileName) =>
        _workspace.InstanceFile(instanceId, $".minecraft/mods/{fileName}");

    private string ModsDirectory(string instanceId) =>
        _workspace.InstanceFile(instanceId, ".minecraft/mods");

    private async Task<string> WriteSourceAsync(string fileName, string content)
    {
        var directory = Path.Combine(_workspace.Root, "entrada");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        await File.WriteAllTextAsync(path, content, TestToken);
        return path;
    }

    private static HttpResponseMessage JarResponse(string content, string fileName)
    {
        var body = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        body.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileNameStar = fileName,
        };

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
    }

    private static HttpClient NoHttpClient() =>
        new(new StubHttpMessageHandler(
            _ => throw new InvalidOperationException("HTTP nao esperado neste teste.")));
}
