using FluentAssertions;
using RedeNerd.Launcher.Core.Application.Manifests;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Manifest;
using RedeNerd.Launcher.Core.Tests.Support;

namespace RedeNerd.Launcher.Core.Tests.Manifests;

public sealed class ManifestServiceTests
{
    private readonly ManifestService _service = new();

    [Fact]
    public void Hash_de_conteudo_ignora_a_ordem_dos_arquivos()
    {
        var first = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/a.jar", "AAA"),
            TestData.RemoteFile(".minecraft/mods/b.jar", "BBB"));
        var second = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/b.jar", "BBB"),
            TestData.RemoteFile(".minecraft/mods/a.jar", "AAA"));

        _service.WithContentHash(first).ContentHash
            .Should().Be(_service.WithContentHash(second).ContentHash);
    }

    [Fact]
    public void Roundtrip_de_serializacao_preserva_o_content_hash()
    {
        var manifest = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/a.jar", "AAA"));
        var stored = _service.WithContentHash(manifest);

        var parsed = _service.Parse(_service.Serialize(stored));

        _service.VerifyContentHash(parsed).Should().BeTrue();
        parsed.Files.Should().HaveCount(1);
        parsed.ContentHash.Should().Be(stored.ContentHash);
    }

    [Fact]
    public void Conteudo_diferente_muda_o_hash()
    {
        var first = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/a.jar", "AAA"));
        var second = TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/a.jar", "OUTRO"));

        _service.WithContentHash(first).ContentHash
            .Should().NotBe(_service.WithContentHash(second).ContentHash);
    }

    [Fact]
    public void Validacao_rejeita_caminho_que_nao_esta_na_forma_canonica()
    {
        var manifest = TestData.Manifest("meu-pack") with
        {
            Files = [new ManifestFileEntry { Path = "mods\\a.jar", Size = 1, Sha256 = TestData.Sha256Hex("x") }],
        };

        var issues = _service.Validate(manifest);

        issues.Should().Contain(issue => issue.Code == ManifestIssueCodes.PathUnsafe && issue.Severity == ManifestIssueSeverity.Error);
    }

    [Fact]
    public void Validacao_rejeita_entrada_sob_pasta_protegida()
    {
        var manifest = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/saves/mundo.dat", "salvo"));

        var issues = _service.Validate(manifest);

        issues.Should().Contain(issue => issue.Code == ManifestIssueCodes.PathProtected);
    }

    [Fact]
    public void Validacao_rejeita_url_sem_hash_e_caminho_duplicado()
    {
        var semHash = TestData.Manifest("meu-pack") with
        {
            Files = [new ManifestFileEntry { Path = ".minecraft/mods/a.jar", Url = "https://cdn.test/a.jar", Size = 1 }],
        };
        _service.Validate(semHash)
            .Should().Contain(issue => issue.Code == ManifestIssueCodes.HashMissing && issue.Severity == ManifestIssueSeverity.Error);

        var duplicado = TestData.Manifest(
            "meu-pack",
            TestData.RemoteFile(".minecraft/mods/a.jar", "AAA"),
            TestData.RemoteFile(".minecraft/mods/a.jar", "BBB"));
        _service.Validate(duplicado)
            .Should().Contain(issue => issue.Code == ManifestIssueCodes.PathDuplicate);
    }

    [Fact]
    public void Arquivo_local_sem_hash_e_aviso_nao_erro()
    {
        var manifest = TestData.Manifest("meu-pack") with
        {
            Files = [new ManifestFileEntry { Path = ".minecraft/config/manual.txt", Size = 12 }],
        };

        var issues = _service.Validate(manifest);

        issues.Should().Contain(issue => issue.Code == ManifestIssueCodes.HashMissing && issue.Severity == ManifestIssueSeverity.Warning);
        Action act = () => _service.EnsureValid(manifest);
        act.Should().NotThrow();
    }

    [Fact]
    public async Task Hash_invalido_e_content_hash_ausente_sao_erro()
    {
        var hashInvalido = TestData.Manifest("meu-pack") with
        {
            Files = [new ManifestFileEntry { Path = ".minecraft/mods/a.jar", Url = "https://cdn.test/a.jar", Size = 1, Sha256 = "abc" }],
        };
        _service.Validate(hashInvalido)
            .Should().Contain(issue => issue.Code == ManifestIssueCodes.HashInvalid);

        var semContentHash = _service.WithContentHash(TestData.Manifest("meu-pack", TestData.RemoteFile(".minecraft/mods/a.jar", "AAA")))
            with
            {
                ContentHash = null,
            };
        Func<Task> act = () =>
        {
            _service.EnsureValid(semContentHash, requireContentHash: true);
            return Task.CompletedTask;
        };

        (await act.Should().ThrowAsync<LauncherException>())
            .Where(exception => exception.Code == LauncherErrorCode.ManifestInvalid);
    }
}
