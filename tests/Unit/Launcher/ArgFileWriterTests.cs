using Rdvex.Launcher.Desktop.Platform;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// Regressão do limite de 32767 caracteres do CreateProcess no Windows: um
/// classpath grande do Minecraft vira argument file (<c>java @arquivo</c>), com
/// caminhos normalizados, aspas preservadas e limpeza do temporário.
/// </summary>
public class ArgFileWriterTests
{
    [Fact]
    public void Classpath_maior_que_o_limite_vira_argument_file()
    {
        var classpath = string.Join(
            ';',
            Enumerable.Range(0, 500).Select(i =>
                $@"C:\Users\Player\AppData\Roaming\.rdvex\libraries\org\example\mod-{i}\mod-{i}-1.0.{i}.jar"));

        var arguments = new List<string>
        {
            "-Xmx2g",
            "-cp",
            classpath,
            "net.minecraft.client.main.Main",
            "--gameDir",
            ".",
        };

        var prepared = ArgFileWriter.Apply(arguments, out var argFile);

        try
        {
            Assert.NotNull(argFile);
            var path = argFile!;
            Assert.True(File.Exists(path));

            // O par -cp/classpath virou um único argumento; o resto fica no lugar.
            Assert.Equal(arguments.Count - 1, prepared.Count);
            Assert.Equal("@" + path, prepared[1]);
            Assert.Equal("net.minecraft.client.main.Main", prepared[2]);
            Assert.All(prepared, argument => Assert.True(argument.Length < ArgFileWriter.DefaultClasspathLimit));

            var inlineLength = prepared.Sum(argument => argument.Length);
            Assert.True(
                inlineLength < ArgFileWriter.DefaultClasspathLimit,
                $"linha de comando reescrita com {inlineLength} caracteres");

            var lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.Equal("-cp", lines[0]);

            var entries = lines[1].Trim('"').Split(';');
            Assert.Equal(500, entries.Length);
            Assert.Equal(
                "C:/Users/Player/AppData/Roaming/.rdvex/libraries/org/example/mod-0/mod-0-1.0.0.jar",
                entries[0]);
            Assert.Equal(
                "C:/Users/Player/AppData/Roaming/.rdvex/libraries/org/example/mod-499/mod-499-1.0.499.jar",
                entries[^1]);
            Assert.DoesNotContain("\\", lines[1]);

            var bytes = File.ReadAllBytes(path);
            Assert.False(
                bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                "argfile não pode começar com BOM");
        }
        finally
        {
            ArgFileWriter.Cleanup(argFile);
        }
    }

    [Fact]
    public void Classpath_pequeno_mantem_argumentos_originais()
    {
        var arguments = new List<string> { "-cp", "a.jar;b.jar", "net.minecraft.client.main.Main" };

        var prepared = ArgFileWriter.Apply(arguments, out var argFile);

        Assert.Null(argFile);
        Assert.Same(arguments, prepared);
    }

    [Fact]
    public void Limpeza_remove_o_arquivo_e_e_idempotente()
    {
        var arguments = new List<string>
        {
            "-cp",
            "a.jar;b.jar",
            "Main",
        };

        // Limite zero força o argfile sem depender do tamanho real do classpath.
        _ = ArgFileWriter.Apply(arguments, out var argFile, classpathLimit: 0);
        Assert.NotNull(argFile);
        Assert.True(File.Exists(argFile));

        // Mesmo caminho que Dispose/Kill usam depois da saída do processo.
        ArgFileWriter.Cleanup(argFile);
        Assert.False(File.Exists(argFile));

        ArgFileWriter.Cleanup(argFile);
        ArgFileWriter.Cleanup(null);
    }

    [Fact]
    public void Entrada_com_espaco_fica_entre_aspas_e_com_barra_normal()
    {
        var classpath = string.Join(
            ';',
            Enumerable.Range(0, 500).Select(i =>
                $@"C:\Users\Joao Silva\AppData\Roaming\.rdvex\libraries\org\example\lib-{i}.jar"));

        var arguments = new List<string> { "-classpath", classpath, "Main" };

        var prepared = ArgFileWriter.Apply(arguments, out var argFile);

        try
        {
            Assert.NotNull(argFile);
            var path = argFile!;
            Assert.Equal("@" + path, prepared[0]);

            var lines = File.ReadAllLines(path);
            Assert.Equal("-classpath", lines[0]);
            Assert.True(lines[1].StartsWith('"'));
            Assert.True(lines[1].EndsWith('"'));
            Assert.DoesNotContain("\\", lines[1]);
            Assert.Contains("C:/Users/Joao Silva/AppData/Roaming/.rdvex/libraries/org/example/lib-0.jar", lines[1]);
            Assert.Contains("C:/Users/Joao Silva/AppData/Roaming/.rdvex/libraries/org/example/lib-499.jar", lines[1]);
            Assert.Equal(500, lines[1].Trim('"').Split(';').Length);
        }
        finally
        {
            ArgFileWriter.Cleanup(argFile);
        }
    }
}
