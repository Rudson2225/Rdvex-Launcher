using FluentAssertions;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Infrastructure.Logging;

namespace Rdvex.Launcher.Core.Tests.Logging;

public sealed class FileLauncherLogTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "rdvex-log-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
            // Temp que o SO ainda segura nao e motivo para reprovar o teste.
        }
        catch (UnauthorizedAccessException)
        {
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Log_cria_diretorio_e_arquivo_do_dia_com_campos_formatados()
    {
        var now = new DateTimeOffset(2026, 12, 5, 14, 3, 22, 123, TimeSpan.Zero);
        using var log = new FileLauncherLog(_directory, utcNow: () => now);

        log.Log(
            LauncherLogLevel.Info,
            "instances",
            "instalacao concluida",
            new Dictionary<string, object?>
            {
                ["instance"] = "alpha",
                ["tamanho"] = 42,
            });

        log.CurrentLogFilePath.Should().Be(Path.Combine(_directory, "launcher-2026-12-05.log"));
        File.Exists(log.CurrentLogFilePath).Should().BeTrue();

        var content = File.ReadAllText(log.CurrentLogFilePath);
        content.Should().Contain("2026-12-05T14:03:22.123Z");
        content.Should().Contain("[Info]");
        content.Should().Contain("instances: instalacao concluida");
        content.Should().Contain("instance=alpha tamanho=42", "as propriedades saem em ordem Ordinal");
    }

    [Fact]
    public void Log_grava_excecao_com_tipo_mensagem_e_stack()
    {
        var now = new DateTimeOffset(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);
        using var log = new FileLauncherLog(_directory, utcNow: () => now);

        log.Log(
            LauncherLogLevel.Error,
            "process",
            "falhou ao iniciar",
            exception: CaptureException());

        var content = File.ReadAllText(log.CurrentLogFilePath);
        content.Should().Contain("[Error]");
        content.Should().Contain("    System.InvalidOperationException: falha controlada");
        content.Should().Contain("   at ", "o stack trace da excecao deve ser preservado");
    }

    [Fact]
    public void Construtor_remove_logs_mais_antigos_que_a_retencao()
    {
        Directory.CreateDirectory(_directory);

        // Hoje e 2026-12-05; retencao 7 mantem de 2026-11-28 em diante.
        var old = Path.Combine(_directory, "launcher-2026-11-27.log");
        var recent = Path.Combine(_directory, "launcher-2026-12-03.log");
        var current = Path.Combine(_directory, "launcher-2026-12-05.log");
        var unrelated = Path.Combine(_directory, "notes.log");
        foreach (var path in new[] { old, recent, current, unrelated })
        {
            File.WriteAllText(path, "conteudo");
        }

        using var log = new FileLauncherLog(
            _directory,
            utcNow: () => new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));

        File.Exists(old).Should().BeFalse("8 dias de idade passam da retencao de 7");
        File.Exists(recent).Should().BeTrue();
        File.Exists(current).Should().BeTrue("o arquivo do dia atual nunca e apagado");
        File.Exists(unrelated).Should().BeTrue("so launcher-*.log entra na limpeza");
    }

    [Fact]
    public void Troca_de_dia_cria_segundo_arquivo()
    {
        var now = new DateTimeOffset(2026, 12, 5, 23, 59, 0, TimeSpan.Zero);
        using var log = new FileLauncherLog(_directory, utcNow: () => now);

        log.Log(LauncherLogLevel.Info, "cat", "primeiro");
        var firstPath = log.CurrentLogFilePath;

        now = now.AddMinutes(2);
        log.Log(LauncherLogLevel.Info, "cat", "segundo");
        var secondPath = log.CurrentLogFilePath;

        firstPath.Should().Be(Path.Combine(_directory, "launcher-2026-12-05.log"));
        secondPath.Should().Be(Path.Combine(_directory, "launcher-2026-12-06.log"));
        File.ReadAllText(firstPath).Should().Contain("primeiro").And.NotContain("segundo");
        File.ReadAllText(secondPath).Should().Contain("segundo");
    }

    [Fact]
    public void Escritas_concorrentes_nao_lancam_e_geram_uma_linha_por_entrada()
    {
        const int count = 256;
        var now = new DateTimeOffset(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);
        using var log = new FileLauncherLog(_directory, utcNow: () => now);

        var act = () =>
        {
            Parallel.For(0, count, index =>
                log.Log(
                    LauncherLogLevel.Info,
                    "concorrencia",
                    "linha",
                    new Dictionary<string, object?> { ["indice"] = index }));
        };

        act.Should().NotThrow();

        var lines = File.ReadAllLines(log.CurrentLogFilePath);
        lines.Should().HaveCount(count);
        lines.Should().OnlyContain(line => line.Contains("indice=", StringComparison.Ordinal));
    }

    [Fact]
    public void Caminho_de_arquivo_como_diretorio_nao_lanca_no_construtor_nem_no_log()
    {
        Directory.CreateDirectory(_directory);
        var filePath = Path.Combine(_directory, "nao-e-um-diretorio");
        File.WriteAllText(filePath, "conteudo");
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        var createAndWrite = () =>
        {
            using var log = new FileLauncherLog(filePath, utcNow: () => now);
            log.Log(LauncherLogLevel.Error, "cat", "mensagem");
        };

        createAndWrite.Should().NotThrow();
    }

    private static InvalidOperationException CaptureException()
    {
        try
        {
            throw new InvalidOperationException("falha controlada");
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }
}
