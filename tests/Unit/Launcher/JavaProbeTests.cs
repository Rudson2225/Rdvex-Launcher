using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Desktop.Platform;

namespace Rdvex.UnitTests.Launcher;

/// <summary>
/// Regressões do parsing de <c>java -version</c>: Java 8 usa <c>1.8...</c>, versões
/// de um componente existem e o vendor real vem escrito junto de "OpenJDK".
/// </summary>
public class JavaProbeTests
{
    [Theory]
    [InlineData("java version \"1.8.0_401\"", 8)]
    [InlineData("openjdk version \"17.0.9\" 2023-10-17", 17)]
    [InlineData("openjdk version \"17\"", 17)]
    [InlineData("openjdk version \"21-ea\" 2023-06-08", 21)]
    [InlineData("openjdk version \"21.0.1+12-LTS\"", 21)]
    public void ParseMajorVersion_aceita_formatos_reais(string line, int expected)
    {
        JavaProbe.ParseMajorVersion(line).Should().Be(expected);
    }

    [Theory]
    [InlineData("sem aspas 17")]
    [InlineData("java version \"\"")]
    [InlineData("java version \"abc\"")]
    public void ParseMajorVersion_rejeita_saida_sem_versao(string line)
    {
        JavaProbe.ParseMajorVersion(line).Should().BeNull();
    }

    [Theory]
    [InlineData("OpenJDK Runtime Environment Microsoft-9380524 (build 17.0.9+8)", "Microsoft")]
    [InlineData("OpenJDK Runtime Environment Corretto-17.0.9.8.1 (build 17.0.9+8)", "Amazon Corretto")]
    [InlineData("OpenJDK Runtime Environment Temurin-21+35", "Eclipse Adoptium")]
    [InlineData("OpenJDK Runtime Environment SapMachine-21+35", "SAP")]
    [InlineData("OpenJDK Runtime Environment Zulu21.30+15-CA", "Azul Zulu")]
    [InlineData("OpenJDK Runtime Environment GraalVM CE 21.0.1", "GraalVM")]
    [InlineData("OpenJDK Runtime Environment Liberica-21.0.1", "Liberica")]
    [InlineData("OpenJDK Runtime Environment (build 21+35)", "OpenJDK")]
    public void DetectVendor_prioriza_distribuidora_antes_do_openjdk(string output, string expected)
    {
        JavaProbe.DetectVendor(output).Should().Be(expected);
    }

    [Fact]
    public void CreateRuntime_nao_copia_arquitetura_do_launcher_para_a_jvm()
    {
        var runtime = JavaProbe.CreateRuntime(
            "/opt/java/bin/java",
            "openjdk version \"17.0.9\"",
            "OpenJDK Runtime Environment Temurin-17.0.9+9",
            17);

        runtime.Architecture.Should().Be(ArchitectureKind.Unknown);
        runtime.MajorVersion.Should().Be(17);
        runtime.Vendor.Should().Be("Eclipse Adoptium");
    }
}
