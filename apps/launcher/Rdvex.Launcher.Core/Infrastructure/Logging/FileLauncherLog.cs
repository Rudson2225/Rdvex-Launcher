using System.Globalization;
using System.Text;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Core.Infrastructure.Logging;

/// <summary>
/// Sink de log em arquivo texto: um arquivo por dia UTC
/// (<c>launcher-yyyy-MM-dd.log</c>), uma linha por entrada, retencao curta.
///
/// <para>
/// Nao segura handle aberto: cada entrada abre, escreve e fecha o arquivo, o que
/// ja entrega o flush imediato e deixa a limpeza de retencao livre para apagar
/// arquivos antigos. O preco e uma abertura por linha, irrelevante para o volume
/// de um launcher. A redacao de segredos continua sendo responsabilidade do
/// decorator <see cref="RedactingLauncherLog"/>; este sink grava o que recebe.
/// </para>
///
/// <para>
/// Falha de IO nunca derruba o host: criacao de diretorio, escrita e limpeza
/// engolem <see cref="IOException"/> e <see cref="UnauthorizedAccessException"/>.
/// </para>
/// </summary>
public sealed class FileLauncherLog : ILauncherLog, IDisposable
{
    private const string FilePrefix = "launcher-";
    private const string FileSuffix = ".log";
    private const string SearchPattern = FilePrefix + "*" + FileSuffix;
    private const string DateFormat = "yyyy-MM-dd";
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private readonly string _logsDirectory;
    private readonly int _retentionDays;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private DateOnly _currentDate;
    private bool _disposed;

    public FileLauncherLog(string logsDirectory, int retentionDays = 7, Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(logsDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(retentionDays);

        _logsDirectory = logsDirectory;
        _retentionDays = retentionDays;
        _utcNow = utcNow ?? (static () => DateTimeOffset.UtcNow);
        _currentDate = DateOnly.FromDateTime(_utcNow().UtcDateTime);

        TryIo(() => Directory.CreateDirectory(_logsDirectory));
        Cleanup();
    }

    /// <summary>Arquivo do dia UTC atual. Pode ainda nao existir se nada foi logado hoje.</summary>
    public string CurrentLogFilePath => GetLogFilePath(DateOnly.FromDateTime(_utcNow().UtcDateTime));

    public void Log(
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        Exception? exception = null)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = _utcNow();
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (today != _currentDate)
            {
                _currentDate = today;
                Cleanup();
            }

            var line = FormatEntry(now, level, category, message, properties, exception);
            TryIo(() => File.AppendAllText(GetLogFilePath(today), line));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        GC.SuppressFinalize(this);
    }

    private void Cleanup()
    {
        var cutoff = _currentDate.AddDays(-_retentionDays);

        string[] files;
        try
        {
            files = Directory.GetFiles(_logsDirectory, SearchPattern);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (NotSupportedException)
        {
            return;
        }

        foreach (var file in files)
        {
            // O arquivo de hoje nunca entra aqui: cutoff <= hoje.
            if (TryParseLogDate(file, out var date) && date < cutoff)
            {
                TryIo(() => File.Delete(file));
            }
        }
    }

    private string GetLogFilePath(DateOnly date) =>
        Path.Combine(
            _logsDirectory,
            FilePrefix + date.ToString(DateFormat, CultureInfo.InvariantCulture) + FileSuffix);

    private static bool TryParseLogDate(string path, out DateOnly date)
    {
        date = default;

        var name = Path.GetFileName(path);
        if (!name.StartsWith(FilePrefix, StringComparison.Ordinal) ||
            !name.EndsWith(FileSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var stamp = name[FilePrefix.Length..^FileSuffix.Length];
        return DateOnly.TryParseExact(
            stamp,
            DateFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    private static string FormatEntry(
        DateTimeOffset timestamp,
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties,
        Exception? exception)
    {
        var builder = new StringBuilder(128);
        builder
            .Append(timestamp.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture))
            .Append(" [")
            .Append(level)
            .Append("] ")
            .Append(category)
            .Append(": ")
            .Append(message);

        if (properties is { Count: > 0 })
        {
            foreach (var property in properties.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
            {
                builder
                    .Append(' ')
                    .Append(property.Key)
                    .Append('=')
                    .Append(Convert.ToString(property.Value, CultureInfo.InvariantCulture));
            }
        }

        builder.AppendLine();

        if (exception is not null)
        {
            builder
                .Append("    ")
                .Append(exception.GetType().FullName)
                .Append(": ")
                .Append(exception.Message)
                .AppendLine();

            if (!string.IsNullOrWhiteSpace(exception.StackTrace))
            {
                builder.AppendLine(exception.StackTrace);
            }
        }

        return builder.ToString();
    }

    private static void TryIo(Action action)
    {
        try
        {
            action();
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (ArgumentException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }
}
