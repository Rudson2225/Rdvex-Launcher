using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;

namespace Rdvex.Launcher.Core.Tests.Manifests;

/// <summary>
/// Contrato do importador .mrpack: o que vira LauncherManifest, o que e
/// descartado e como o InstanceId se mantem deterministico e valido.
/// </summary>
public sealed class MrpackImportServiceTests
{
    private const string Sha1 = "0123456789abcdef0123456789abcdef01234567";
    private const string DefaultDependencies = """{ "minecraft": "1.21.1", "fabric-loader": "0.16.9" }""";

    private static readonly string Sha512A = new('a', 128);
    private static readonly string Sha512B = new('b', 128);

    private static readonly string DefaultFiles = $$"""
        [
          {
            "path": "mods/sodium.jar",
            "hashes": { "sha1": "{{Sha1}}", "sha512": "{{Sha512A}}" },
            "env": { "client": "required" },
            "downloads": ["https://cdn.modrinth.com/data/sodium.jar"],
            "fileSize": 1234
          },
          {
            "path": "mods/optional.jar",
            "hashes": { "sha512": "{{Sha512B}}" },
            "env": { "client": "optional" },
            "downloads": ["https://cdn.modrinth.com/data/optional.jar"],
            "fileSize": 4321
          },
          {
            "path": "mods/server-only.jar",
            "hashes": { "sha512": "{{Sha512B}}" },
            "env": { "client": "unsupported" },
            "downloads": ["https://cdn.modrinth.com/data/server-only.jar"],
            "fileSize": 10
          },
          {
            "path": "mods/sha1-only.jar",
            "hashes": { "sha1": "{{Sha1}}" },
            "env": { "client": "required" },
            "downloads": ["https://cdn.modrinth.com/data/sha1-only.jar"],
            "fileSize": 11
          },
          {
            "path": "mods/no-url.jar",
            "hashes": { "sha512": "{{Sha512B}}" },
            "downloads": [],
            "fileSize": 12
          },
          {
            "path": "mods/ftp.jar",
            "hashes": { "sha512": "{{Sha512B}}" },
            "downloads": ["ftp://example.test/ftp.jar"],
            "fileSize": 13
          }
        ]
        """;

    private readonly ManifestService _manifests = new();

    [Fact]
    public void Import_de_stream_valido_produz_manifest_instalavel()
    {
        using var archive = Archive(Index(), ("overrides/config/example.txt", "x"));

        var manifest = MrpackImportService.Import(archive, "hint.mrpack", _manifests);

        manifest.InstanceName.Should().Be("Aventura Épica");
        manifest.InstanceId.Should().StartWith("mrpack-aventura-pica-");
        InstanceIdRule.IsValid(manifest.InstanceId).Should().BeTrue();
        manifest.MinecraftVersion.Should().Be("1.21.1");
        manifest.Loader.Should().Be("fabric");
        manifest.LoaderVersion.Should().Be("0.16.9");
        manifest.JavaMajorVersion.Should().BeNull();
        manifest.Files.Should().HaveCount(2);

        var sodium = manifest.FindFile("mods/sodium.jar");
        sodium.Should().NotBeNull();
        sodium!.Url.Should().Be("https://cdn.modrinth.com/data/sodium.jar");
        sodium.Size.Should().Be(1234);
        sodium.Sha512.Should().Be(Sha512A);
        sodium.Sha256.Should().BeNull();
        sodium.IsRequired.Should().BeTrue();

        manifest.FindFile("mods/optional.jar").Should().NotBeNull();
        manifest.TotalSize.Should().Be(5555);

        manifest.Provenance.Should().NotBeNull();
        manifest.Provenance!.Source.Should().Be("modrinth");
        manifest.Provenance.ProjectId.Should().Be("aventura-pica");
        manifest.Provenance.VersionId.Should().Be("1.0.0");
        manifest.Provenance.IsSigned.Should().BeFalse();
        manifest.IsPinned.Should().BeFalse();
        manifest.LastVerifiedAt.Should().BeNull();

        manifest.ContentHash.Should().NotBeNullOrWhiteSpace();
        _manifests.VerifyContentHash(manifest).Should().BeTrue();

        archive.CanRead.Should().BeTrue();
    }

    [Fact]
    public void Import_do_mesmo_archive_gera_o_mesmo_instance_id()
    {
        var bytes = Bytes(Index());

        using var first = new MemoryStream(bytes);
        using var second = new MemoryStream(bytes);

        var firstManifest = MrpackImportService.Import(first, null, _manifests);
        var secondManifest = MrpackImportService.Import(second, null, _manifests);

        firstManifest.InstanceId.Should().Be(secondManifest.InstanceId);
    }

    [Fact]
    public void Import_ignora_unsupported_e_entradas_sem_url_ou_sha512()
    {
        using var archive = Archive(Index());

        var manifest = MrpackImportService.Import(archive, null, _manifests);

        manifest.Files.Select(static file => file.Path)
            .Should().Equal("mods/sodium.jar", "mods/optional.jar");
    }

    [Fact]
    public void Zip_sem_index_na_raiz_falha_com_manifest_not_found()
    {
        using var archive = Archive(null, ("overrides/config/example.txt", "x"));

        var exception = Assert.Throws<LauncherException>(
            () => MrpackImportService.Import(archive, null, _manifests));

        exception.Code.Should().Be(LauncherErrorCode.ManifestNotFound);
        exception.Context["entry"].Should().Be("modrinth.index.json");
    }

    [Fact]
    public void Format_version_diferente_de_1_falha_com_manifest_invalid()
    {
        using var archive = Archive(Index(formatVersion: 2));

        var exception = Assert.Throws<LauncherException>(
            () => MrpackImportService.Import(archive, null, _manifests));

        exception.Code.Should().Be(LauncherErrorCode.ManifestInvalid);
        exception.Context["formatVersion"].Should().Be("2");
    }

    [Fact]
    public void Json_malformado_falha_com_manifest_invalid()
    {
        using var archive = Archive("{ \"formatVersion\": ");

        var exception = Assert.Throws<LauncherException>(
            () => MrpackImportService.Import(archive, null, _manifests));

        exception.Code.Should().Be(LauncherErrorCode.ManifestInvalid);
        exception.InnerException.Should().BeAssignableTo<JsonException>();
    }

    [Theory]
    [InlineData("""{ "minecraft": "1.21.1" }""")]
    [InlineData("""{ "minecraft": "1.21.1", "forge": "47.2.0" }""")]
    public void Loader_ausente_ou_nao_suportado_falha(string dependencies)
    {
        using var archive = Archive(Index(dependencies: dependencies));

        var exception = Assert.Throws<LauncherException>(
            () => MrpackImportService.Import(archive, null, _manifests));

        exception.Code.Should().Be(LauncherErrorCode.ManifestInvalid);
        exception.Context["dependencies"].Should().Contain("minecraft");
        exception.Message.Should().Contain("Loader");
    }

    [Fact]
    public void Neoforge_e_reconhecido()
    {
        using var archive = Archive(Index(
            dependencies: """{ "minecraft": "1.21.1", "neoforge": "21.1.80" }"""));

        var manifest = MrpackImportService.Import(archive, null, _manifests);

        manifest.Loader.Should().Be("neoforge");
        manifest.LoaderVersion.Should().Be("21.1.80");
    }

    [Fact]
    public void Stream_nao_seekable_falha_com_manifest_invalid()
    {
        // GZipStream e legivel mas nao-seekable; o conteudo nem e lido.
        using var nonSeekable = new GZipStream(new MemoryStream(), CompressionMode.Decompress);

        var exception = Assert.Throws<LauncherException>(
            () => MrpackImportService.Import(nonSeekable, null, _manifests));

        exception.Code.Should().Be(LauncherErrorCode.ManifestInvalid);
        exception.Message.Should().Contain("seekable");
    }

    [Fact]
    public void Import_usa_name_hint_quando_index_nao_declara_nome()
    {
        using var archive = Archive(Index(name: ""));

        var manifest = MrpackImportService.Import(archive, "meu-pack", _manifests);

        manifest.InstanceName.Should().Be("meu-pack");
    }

    [Fact]
    public void Instance_id_longo_e_truncado_mas_continua_valido()
    {
        using var archive = Archive(Index(name: new string('N', 120)));

        var manifest = MrpackImportService.Import(archive, null, _manifests);

        manifest.InstanceId.Length.Should().Be(InstanceIdRule.MaxLength);
        InstanceIdRule.IsValid(manifest.InstanceId).Should().BeTrue();
    }

    [Fact]
    public void Import_de_arquivo_temporario_funciona_e_nao_trava_o_arquivo()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rdvex-mrpack-{Guid.NewGuid():N}.mrpack");
        try
        {
            File.WriteAllBytes(path, Bytes(Index()));

            var manifest = MrpackImportService.Import(path, _manifests);

            manifest.InstanceName.Should().Be("Aventura Épica");
            manifest.Files.Should().HaveCount(2);

            File.Delete(path);
            File.Exists(path).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Import_de_arquivo_inexistente_falha_com_manifest_not_found()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rdvex-mrpack-{Guid.NewGuid():N}.mrpack");

        var exception = Assert.Throws<LauncherException>(
            () => MrpackImportService.Import(path, _manifests));

        exception.Code.Should().Be(LauncherErrorCode.ManifestNotFound);
        exception.Context["path"].Should().Be(path);
    }

    private static string Index(
        string? files = null,
        string? dependencies = null,
        string name = "Aventura Épica",
        string versionId = "1.0.0",
        int formatVersion = 1) => $$"""
        {
          "formatVersion": {{formatVersion}},
          "game": "minecraft",
          "versionId": "{{versionId}}",
          "name": "{{name}}",
          "dependencies": {{dependencies ?? DefaultDependencies}},
          "files": {{files ?? DefaultFiles}}
        }
        """;

    private static MemoryStream Archive(string? indexJson, params (string Path, string Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (indexJson is not null)
            {
                WriteEntry(zip, "modrinth.index.json", indexJson);
            }

            foreach (var (path, content) in entries)
            {
                WriteEntry(zip, path, content);
            }
        }

        stream.Position = 0;
        return stream;
    }

    private static void WriteEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static byte[] Bytes(string indexJson)
    {
        using var archive = Archive(indexJson);
        return archive.ToArray();
    }
}
