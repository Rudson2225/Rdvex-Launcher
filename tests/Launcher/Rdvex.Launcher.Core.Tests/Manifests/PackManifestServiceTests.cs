using FluentAssertions;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;

namespace Rdvex.Launcher.Core.Tests.Manifests;

/// <summary>
/// Contrato do manifest de pack no launcher: mesmas regras do validador do
/// backend, mas com erro tipado do Core e o campo culpado no contexto.
/// </summary>
public sealed class PackManifestServiceTests
{
    private const string LoaderSha1 = "9b2a1c4d5e6f708192a3b4c5d6e7f8091a2b3c4d";
    private const string SodiumSha1 = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";

    private const string DefaultMods = """
        [
          {
            "name": "Sodium",
            "url": "https://cdn.rdvex.test/packs/mods/sodium.jar",
            "sha1": "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678"
          }
        ]
        """;

    private readonly PackManifestService _service = new(new SystemFileSystem());

    [Fact]
    public void Load_de_fixture_valido_devolve_o_manifest()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Manifests", "fixtures", "valid-pack.json");

        var manifest = _service.Load(path);

        manifest.SchemaVersion.Should().Be(1);
        manifest.PackModLoader.Should().Be("fabric");
        manifest.PackModLoaderUrl.Should().Be("https://cdn.rdvex.test/packs/loader/fabric-0.16.9.json");
        manifest.PackModLoaderHash.Should().Be(LoaderSha1);
        manifest.Mods.Should().HaveCount(2);
        manifest.Mods.Select(static mod => mod.Name).Should().Equal("Sodium", "Lithium");
        manifest.Config.HasValue.Should().BeTrue();
        manifest.Config!.Value.GetProperty("memoryMb").GetInt32().Should().Be(4096);
    }

    [Fact]
    public void Parse_aceita_loader_case_insensitive_e_hash_sha256()
    {
        var manifest = _service.Parse(Json(loader: "NeoForge", loaderHash: new string('A', 64)));

        manifest.PackModLoader.Should().Be("NeoForge");
        manifest.Mods.Should().ContainSingle();
    }

    [Fact]
    public void Schema_version_abaixo_do_minimo_e_rejeitada()
    {
        var exception = Rejeitado(Json(schemaVersion: 0));

        exception.Context["field"].Should().Be("schemaVersion");
        exception.Context["errors"].Should().Contain("pack_manifest.schema_unsupported");
    }

    [Fact]
    public void Loader_fora_de_fabric_e_neoforge_e_rejeitado()
    {
        var exception = Rejeitado(Json(loader: "forge"));

        exception.Context["field"].Should().Be("packModLoader");
        exception.Context["errors"].Should().Contain("pack_manifest.loader_unsupported");
    }

    [Fact]
    public void Url_http_do_loader_e_rejeitada()
    {
        var exception = Rejeitado(Json(loaderUrl: "http://cdn.rdvex.test/packs/loader/fabric.json"));

        exception.Context["field"].Should().Be("packModLoaderURL");
        exception.Context["errors"].Should().Contain("pack_manifest.loader_url_invalid");
    }

    [Fact]
    public void Url_http_do_mod_e_rejeitada()
    {
        var exception = Rejeitado(Json(mods: Mods(url: "http://cdn.rdvex.test/packs/mods/sodium.jar")));

        exception.Context["field"].Should().Be("mods[0].url");
        exception.Context["errors"].Should().Contain("pack_manifest.mod_url_invalid");
    }

    [Fact]
    public void Hash_do_loader_com_tamanho_errado_e_rejeitado()
    {
        var exception = Rejeitado(Json(loaderHash: "abc123"));

        exception.Context["field"].Should().Be("packModLoaderHash");
        exception.Context["errors"].Should().Contain("pack_manifest.loader_hash_invalid");
    }

    [Fact]
    public void Pack_sem_mods_e_rejeitado()
    {
        var exception = Rejeitado(Json(mods: "[]"));

        exception.Context["field"].Should().Be("mods");
        exception.Context["errors"].Should().Contain("pack_manifest.mods_empty");
    }

    [Fact]
    public void Pack_com_mods_nulo_e_rejeitado()
    {
        var exception = Rejeitado(Json(mods: "null"));

        exception.Context["field"].Should().Be("mods");
        exception.Context["errors"].Should().Contain("pack_manifest.mods_empty");
    }

    [Fact]
    public void Mod_sem_nome_e_rejeitado()
    {
        var exception = Rejeitado(Json(mods: Mods(name: "")));

        exception.Context["field"].Should().Be("mods[0].name");
        exception.Context["errors"].Should().Contain("pack_manifest.mod_name_missing");
    }

    [Fact]
    public void Sha1_do_mod_fora_do_formato_e_rejeitado()
    {
        var exception = Rejeitado(Json(mods: Mods(sha1: "1234")));

        exception.Context["field"].Should().Be("mods[0].sha1");
        exception.Context["errors"].Should().Contain("pack_manifest.mod_sha1_invalid");
    }

    [Fact]
    public void Mod_duplicado_por_url_e_sha1_e_rejeitado()
    {
        var exception = Rejeitado(Json(mods: DuplicatedMods));

        exception.Context["field"].Should().Be("mods[1]");
        exception.Context["errors"].Should().Contain("pack_manifest.mod_duplicate");
    }

    [Fact]
    public void Json_malformado_e_manifest_invalido()
    {
        var exception = Assert.Throws<LauncherException>(() => _service.Parse("{ \"schemaVersion\": "));

        exception.Code.Should().Be(LauncherErrorCode.ManifestInvalid);
        exception.Message.Should().Contain("ilegivel");
    }

    [Fact]
    public void Load_de_arquivo_inexistente_falha_com_manifest_not_found()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Manifests", "fixtures", "nao-existe.json");

        var exception = Assert.Throws<LauncherException>(() => _service.Load(path));

        exception.Code.Should().Be(LauncherErrorCode.ManifestNotFound);
        exception.Context["path"].Should().Be(path);
    }

    private static string Json(
        int schemaVersion = 1,
        string loader = "fabric",
        string loaderUrl = "https://cdn.rdvex.test/packs/loader/fabric.json",
        string loaderHash = LoaderSha1,
        string mods = DefaultMods) => $$"""
        {
          "schemaVersion": {{schemaVersion}},
          "packModLoader": "{{loader}}",
          "packModLoaderURL": "{{loaderUrl}}",
          "packModLoaderHash": "{{loaderHash}}",
          "mods": {{mods}},
          "config": { "memoryMb": 4096 }
        }
        """;

    private static string Mods(
        string name = "Sodium",
        string url = "https://cdn.rdvex.test/packs/mods/sodium.jar",
        string sha1 = SodiumSha1) => $$"""
        [
          { "name": "{{name}}", "url": "{{url}}", "sha1": "{{sha1}}" }
        ]
        """;

    private static string DuplicatedMods => $$"""
        [
          { "name": "Sodium", "url": "https://cdn.rdvex.test/packs/mods/sodium.jar", "sha1": "{{SodiumSha1}}" },
          { "name": "Sodium de novo", "url": "https://cdn.rdvex.test/packs/mods/sodium.jar", "sha1": "{{SodiumSha1}}" }
        ]
        """;

    private LauncherException Rejeitado(string json)
    {
        var exception = Assert.Throws<LauncherException>(() => _service.Parse(json));

        exception.Code.Should().Be(LauncherErrorCode.ManifestInvalid);
        return exception;
    }
}
