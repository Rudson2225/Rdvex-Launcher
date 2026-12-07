using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Infrastructure.Paths;

namespace Rdvex.Launcher.Core.Tests.Infrastructure.Paths;

/// <summary>
/// O <c>DefaultPathProvider</c> e o dono unico do nome do launcher: o adapter
/// entrega o diretorio base da plataforma e o provider acrescenta
/// <c>RdvexLauncher</c> uma unica vez.
/// </summary>
public sealed class DefaultPathProviderTests
{
    [Fact]
    public void Windows_usa_AppData_para_raiz_e_LocalAppData_para_cache()
    {
        var appData = Base("windows", "AppData", "Roaming");
        var localAppData = Base("windows", "AppData", "Local");

        var paths = new DefaultPathProvider(new FakePlatform(appData, localAppData));

        paths.RootDirectory.Should().Be(Path.Combine(appData, DefaultPathProvider.LauncherDirectoryName));
        paths.CacheDirectory.Should().Be(Path.Combine(localAppData, DefaultPathProvider.LauncherDirectoryName));
    }

    [Fact]
    public void Mac_usa_Application_Support_para_raiz_e_Caches_para_cache()
    {
        var applicationSupport = Base("macos", "Library", "Application Support");
        var caches = Base("macos", "Library", "Caches");

        var paths = new DefaultPathProvider(new FakePlatform(applicationSupport, caches));

        paths.RootDirectory.Should().Be(Path.Combine(applicationSupport, DefaultPathProvider.LauncherDirectoryName));
        paths.CacheDirectory.Should().Be(Path.Combine(caches, DefaultPathProvider.LauncherDirectoryName));
    }

    [Fact]
    public void Linux_usa_XDG_data_para_raiz_e_XDG_cache_para_cache()
    {
        var dataHome = Base("linux", "share");
        var cacheHome = Base("linux", "cache");

        var paths = new DefaultPathProvider(new FakePlatform(dataHome, cacheHome));

        paths.RootDirectory.Should().Be(Path.Combine(dataHome, DefaultPathProvider.LauncherDirectoryName));
        paths.CacheDirectory.Should().Be(Path.Combine(cacheHome, DefaultPathProvider.LauncherDirectoryName));
    }

    [Fact]
    public void Nome_do_launcher_nunca_aparece_duas_vezes()
    {
        var platforms = new[]
        {
            new FakePlatform(Base("windows", "AppData", "Roaming"), Base("windows", "AppData", "Local")),
            new FakePlatform(Base("macos", "Library", "Application Support"), Base("macos", "Library", "Caches")),
            new FakePlatform(Base("linux", "share"), Base("linux", "cache")),
        };

        foreach (var platform in platforms)
        {
            var paths = new DefaultPathProvider(platform);
            NameSegments(paths.RootDirectory).Should().Be(1, paths.RootDirectory);
            NameSegments(paths.CacheDirectory).Should().Be(1, paths.CacheDirectory);
        }
    }

    [Fact]
    public void Raiz_sobrescrita_mantem_cache_dentro_dela()
    {
        var root = Base("portable", "RdvexLauncher");

        var paths = new DefaultPathProvider(new FakePlatform("/fake/appdata", "/fake/cache"), root);

        paths.RootDirectory.Should().Be(root);
        paths.CacheDirectory.Should().Be(Path.Combine(root, "cache"));
    }

    [Fact]
    public void Override_relativo_e_normalizado_para_caminho_absoluto()
    {
        var expected = Path.GetFullPath("raiz-portatil");

        var paths = new DefaultPathProvider(
            new FakePlatform("/fake/appdata", "/fake/cache"),
            "raiz-portatil");

        paths.RootDirectory.Should().Be(expected);
        paths.CacheDirectory.Should().Be(Path.Combine(expected, "cache"));
    }

    [Fact]
    public void Override_invalido_cai_no_diretorio_padrao_sem_lancar()
    {
        var appData = Base("windows", "AppData", "Roaming");
        var cache = Base("windows", "AppData", "Local");

        var paths = new DefaultPathProvider(new FakePlatform(appData, cache), "invalido\0demais");

        paths.RootDirectory.Should().Be(Path.Combine(appData, DefaultPathProvider.LauncherDirectoryName));
        paths.CacheDirectory.Should().Be(Path.Combine(cache, DefaultPathProvider.LauncherDirectoryName));
    }

    private static string Base(params string[] segments) =>
        Path.Combine([Path.GetTempPath(), .. segments]);

    private static int NameSegments(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Count(segment => segment == DefaultPathProvider.LauncherDirectoryName);

    private sealed class FakePlatform(string applicationData, string cache) : IPlatform
    {
        public OperatingSystemKind OperatingSystem => OperatingSystemKind.Unknown;

        public ArchitectureKind Architecture => ArchitectureKind.X64;

        public string? OperatingSystemVersion => "test";

        public bool HasCapability(PlatformCapability capability) => false;

        public string GetDirectory(PlatformDirectory directory) => directory switch
        {
            PlatformDirectory.ApplicationData => applicationData,
            PlatformDirectory.Cache => cache,
            PlatformDirectory.Temporary => Path.GetTempPath(),
            _ => throw new ArgumentOutOfRangeException(nameof(directory), directory, null),
        };
    }
}
