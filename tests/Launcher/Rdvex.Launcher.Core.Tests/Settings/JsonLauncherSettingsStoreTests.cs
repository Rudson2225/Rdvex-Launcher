using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Infrastructure.Settings;

namespace Rdvex.Launcher.Core.Tests.Settings;

/// <summary>
/// O store de preferencias precisa sobreviver a arquivo ausente e JSON
/// quebrado: um settings.json corrompido nao pode impedir o launcher de abrir.
/// </summary>
public sealed class JsonLauncherSettingsStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rdvex-settings-").FullName;
    private readonly string _settingsPath;

    public JsonLauncherSettingsStoreTests()
    {
        _settingsPath = Path.Combine(_root, "settings.json");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Round_trip_preserva_todos_os_campos_e_nao_deixa_tmp()
    {
        var store = new JsonLauncherSettingsStore(_settingsPath);
        var settings = new LauncherSettings
        {
            MinMemoryMb = 2048,
            MaxMemoryMb = 8192,
            DataDirectoryOverride = Path.Combine(_root, "dados"),
            JavaExecutableOverride = "/opt/java/bin/java",
        };

        store.Save(settings);

        store.Load().Should().Be(settings);
        File.Exists(_settingsPath).Should().BeTrue();
        File.Exists(_settingsPath + ".tmp").Should().BeFalse("a escrita atomica move o temporario");
    }

    [Fact]
    public void Arquivo_ausente_devolve_defaults()
    {
        var store = new JsonLauncherSettingsStore(_settingsPath);

        store.Load().Should().Be(new LauncherSettings());
    }

    [Fact]
    public void Json_invalido_devolve_defaults_sem_lancar()
    {
        File.WriteAllText(_settingsPath, "{ isto nao e json");
        var store = new JsonLauncherSettingsStore(_settingsPath);

        var load = () => store.Load();

        load.Should().NotThrow();
        load().Should().Be(new LauncherSettings());
    }

    [Fact]
    public void Min_maior_que_Max_volta_aos_defaults_de_memoria()
    {
        var store = new JsonLauncherSettingsStore(_settingsPath);
        File.WriteAllText(
            _settingsPath,
            """{"minMemoryMb":8192,"maxMemoryMb":2048}""");

        var loaded = store.Load();

        loaded.MinMemoryMb.Should().Be(LauncherSettings.DefaultMinMemoryMb);
        loaded.MaxMemoryMb.Should().Be(LauncherSettings.DefaultMaxMemoryMb);
    }

    [Theory]
    [InlineData(0, 4096)]
    [InlineData(1024, 0)]
    [InlineData(-1, 4096)]
    public void Memoria_nao_positiva_volta_aos_defaults(int min, int max)
    {
        var store = new JsonLauncherSettingsStore(_settingsPath);
        File.WriteAllText(
            _settingsPath,
            $$"""{"minMemoryMb":{{min}},"maxMemoryMb":{{max}}}""");

        var loaded = store.Load();

        loaded.MinMemoryMb.Should().Be(LauncherSettings.DefaultMinMemoryMb);
        loaded.MaxMemoryMb.Should().Be(LauncherSettings.DefaultMaxMemoryMb);
    }

    [Theory]
    [InlineData(100, 512, 256, 512)]
    [InlineData(512, 80000, 512, 65536)]
    [InlineData(100, 80000, 256, 65536)]
    public void Memoria_fora_da_faixa_e_limitada_aos_extremos(int min, int max, int expectedMin, int expectedMax)
    {
        var store = new JsonLauncherSettingsStore(_settingsPath);
        File.WriteAllText(
            _settingsPath,
            $$"""{"minMemoryMb":{{min}},"maxMemoryMb":{{max}}}""");

        var loaded = store.Load();

        loaded.MinMemoryMb.Should().Be(expectedMin);
        loaded.MaxMemoryMb.Should().Be(expectedMax);
    }

    [Fact]
    public void Caminhos_em_branco_viram_null()
    {
        var store = new JsonLauncherSettingsStore(_settingsPath);
        store.Save(new LauncherSettings
        {
            DataDirectoryOverride = "   ",
            JavaExecutableOverride = string.Empty,
        });

        var loaded = store.Load();

        loaded.DataDirectoryOverride.Should().BeNull();
        loaded.JavaExecutableOverride.Should().BeNull();
    }

    [Fact]
    public void Caminho_padrao_fica_sob_ApplicationData_do_launcher()
    {
        JsonLauncherSettingsStore.DefaultSettingsPath.Should().Be(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "RdvexLauncher",
                "settings.json"));
    }
}
