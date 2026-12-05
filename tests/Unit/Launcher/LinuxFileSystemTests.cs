using FluentAssertions;
using Rdvex.Launcher.Desktop.Platform.Linux;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// O Core trata caminhos devolvidos por <c>IFileSystem</c> como completos
/// (classpath, verifier, reconciliação). O adapter Linux precisa cumprir o
/// mesmo contrato do <c>SystemFileSystem</c>.
/// </summary>
public sealed class LinuxFileSystemTests
{
    [Fact]
    public void Enumeracoes_devolvem_caminhos_completos()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), $"rdvex-lfs-{Guid.NewGuid():N}");
        var instances = Path.Combine(root, "instances");
        var instance = Path.Combine(instances, "alpha");

        try
        {
            Directory.CreateDirectory(instance);
            File.WriteAllText(Path.Combine(instance, "instance.json"), "{}");

            var fileSystem = new LinuxFileSystem();

            var directories = fileSystem.EnumerateDirectories(instances);
            directories.Should().ContainSingle();
            directories[0].Should().Be(instance);
            Path.IsPathRooted(directories[0]).Should().BeTrue();

            var files = fileSystem.EnumerateFiles(instance, "*.json", recursive: false);
            files.Should().ContainSingle();
            Path.IsPathRooted(files[0]).Should().BeTrue();
            File.Exists(files[0]).Should().BeTrue();
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
