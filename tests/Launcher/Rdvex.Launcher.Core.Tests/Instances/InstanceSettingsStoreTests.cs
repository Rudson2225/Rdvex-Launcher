using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Infrastructure.Instances;
using Rdvex.Launcher.Core.Tests.Support;

namespace Rdvex.Launcher.Core.Tests.Instances;

/// <summary>
/// Preferencias por instancia: ausentes/ilegiveis viram defaults, a faixa de
/// memoria e normalizada e o arquivo fica fora de <c>.rn</c> para sobreviver a
/// reparos. Duas instancias nunca compartilham o mesmo arquivo.
/// </summary>
public sealed class InstanceSettingsStoreTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _workspace.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Arquivo_ausente_devolve_defaults()
    {
        var store = CreateStore();

        var settings = await store.LoadAsync("alpha", TestToken);

        settings.Should().Be(new InstanceSettings());
        settings.MinMemoryMb.Should().BeNull();
        settings.MaxMemoryMb.Should().BeNull();
    }

    [Fact]
    public async Task Round_trip_preserva_campos_e_nao_deixa_tmp()
    {
        var store = CreateStore();
        CreateInstance("alpha");
        var settings = new InstanceSettings
        {
            MinMemoryMb = 2048,
            MaxMemoryMb = 8192,
            JavaExecutablePath = "/opt/java/bin/java",
            AdditionalJvmArguments = "-XX:+UseG1GC",
        };

        await store.SaveAsync("alpha", settings, TestToken);

        (await store.LoadAsync("alpha", TestToken)).Should().Be(settings);
        File.Exists(store.GetSettingsPath("alpha")).Should().BeTrue();
        File.Exists(store.GetSettingsPath("alpha") + ".tmp").Should().BeFalse();
    }

    [Fact]
    public async Task Arquivo_fica_na_raiz_da_instancia_fora_de_rn()
    {
        var store = CreateStore();
        var instanceDirectory = CreateInstance("alpha");

        await store.SaveAsync("alpha", new InstanceSettings { MaxMemoryMb = 4096 }, TestToken);

        store.GetSettingsPath("alpha").Should().Be(
            Path.Combine(instanceDirectory, InstanceLayout.SettingsFileName));
        Path.GetDirectoryName(store.GetSettingsPath("alpha")).Should().Be(instanceDirectory);
        _workspace.FileSystem.DirectoryExists(InstanceLayout.GetInternalDirectory(instanceDirectory))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Json_invalido_devolve_defaults_sem_lancar()
    {
        var store = CreateStore();
        CreateInstance("alpha");
        await File.WriteAllTextAsync(store.GetSettingsPath("alpha"), "{ isto nao e json", TestToken);

        var settings = await store.LoadAsync("alpha", TestToken);

        settings.Should().Be(new InstanceSettings());
    }

    [Fact]
    public async Task Schema_desconhecido_devolve_defaults()
    {
        var store = CreateStore();
        CreateInstance("alpha");
        await File.WriteAllTextAsync(
            store.GetSettingsPath("alpha"),
            """{"schemaVersion":99,"minMemoryMb":2048,"maxMemoryMb":4096}""",
            TestToken);

        (await store.LoadAsync("alpha", TestToken)).Should().Be(new InstanceSettings());
    }

    [Fact]
    public async Task Memoria_fora_da_faixa_e_limitada_aos_extremos()
    {
        var store = CreateStore();
        CreateInstance("alpha");
        await File.WriteAllTextAsync(
            store.GetSettingsPath("alpha"),
            """{"minMemoryMb":100,"maxMemoryMb":80000}""",
            TestToken);

        var settings = await store.LoadAsync("alpha", TestToken);

        settings.MinMemoryMb.Should().Be(InstanceSettings.MinimumAllowedMemoryMb);
        settings.MaxMemoryMb.Should().Be(InstanceSettings.MaximumAllowedMemoryMb);
    }

    [Theory]
    [InlineData(0, 4096, null, 4096)]
    [InlineData(-1, 4096, null, 4096)]
    [InlineData(1024, 0, 1024, null)]
    [InlineData(1024, -1, 1024, null)]
    public async Task Memoria_nao_positiva_vira_null_para_usar_global(
        int min,
        int max,
        int? expectedMin,
        int? expectedMax)
    {
        var store = CreateStore();
        CreateInstance("alpha");
        await File.WriteAllTextAsync(
            store.GetSettingsPath("alpha"),
            $$"""{"minMemoryMb":{{min}},"maxMemoryMb":{{max}}}""",
            TestToken);

        var settings = await store.LoadAsync("alpha", TestToken);

        settings.MinMemoryMb.Should().Be(expectedMin);
        settings.MaxMemoryMb.Should().Be(expectedMax);
    }

    [Fact]
    public async Task Min_maior_que_Max_volta_para_global()
    {
        var store = CreateStore();
        CreateInstance("alpha");
        await File.WriteAllTextAsync(
            store.GetSettingsPath("alpha"),
            """{"minMemoryMb":8192,"maxMemoryMb":2048}""",
            TestToken);

        var settings = await store.LoadAsync("alpha", TestToken);

        settings.MinMemoryMb.Should().BeNull();
        settings.MaxMemoryMb.Should().BeNull();
    }

    [Fact]
    public async Task Save_normaliza_memoria_e_campos_em_branco()
    {
        var store = CreateStore();
        CreateInstance("alpha");

        await store.SaveAsync(
            "alpha",
            new InstanceSettings
            {
                MinMemoryMb = 8192,
                MaxMemoryMb = 1024,
                JavaExecutablePath = "   ",
                AdditionalJvmArguments = string.Empty,
            },
            TestToken);

        var settings = await store.LoadAsync("alpha", TestToken);

        settings.MinMemoryMb.Should().BeNull();
        settings.MaxMemoryMb.Should().BeNull();
        settings.JavaExecutablePath.Should().BeNull();
        settings.AdditionalJvmArguments.Should().BeNull();
    }

    [Fact]
    public async Task Cada_instancia_tem_seu_proprio_arquivo()
    {
        var store = CreateStore();
        CreateInstance("alpha");
        CreateInstance("beta");

        await store.SaveAsync(
            "alpha",
            new InstanceSettings { MinMemoryMb = 2048, MaxMemoryMb = 4096 },
            TestToken);

        (await store.LoadAsync("alpha", TestToken)).MinMemoryMb.Should().Be(2048);
        (await store.LoadAsync("beta", TestToken)).Should().Be(new InstanceSettings());
        store.GetSettingsPath("alpha").Should().NotBe(store.GetSettingsPath("beta"));
    }

    [Fact]
    public async Task Save_cria_pasta_da_instancia_quando_ainda_nao_existe()
    {
        var store = CreateStore();

        await store.SaveAsync("ghost", new InstanceSettings { MaxMemoryMb = 2048 }, TestToken);

        File.Exists(store.GetSettingsPath("ghost")).Should().BeTrue();
        (await store.LoadAsync("ghost", TestToken)).MaxMemoryMb.Should().Be(2048);
    }

    private JsonInstanceSettingsStore CreateStore() =>
        new(_workspace.Paths, _workspace.FileSystem);

    private string CreateInstance(string instanceId)
    {
        var directory = _workspace.Paths.GetInstanceDirectory(instanceId);
        _workspace.FileSystem.CreateDirectory(directory);
        return directory;
    }
}
