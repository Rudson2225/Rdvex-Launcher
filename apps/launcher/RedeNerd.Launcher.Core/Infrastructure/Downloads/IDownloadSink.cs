using RedeNerd.Launcher.Core.Abstractions.Downloads;

namespace RedeNerd.Launcher.Core.Infrastructure.Downloads;

/// <summary>
/// Observador de um download em execucao. O runner reporta; quem consome
/// decide o que fazer (lote atualiza progresso, tarefa unica atualiza estado).
/// </summary>
internal interface IDownloadSink
{
    void OnStarted(string displayName);

    void OnBytes(long bytes);

    void OnState(DownloadTaskState state);
}

/// <summary>
/// Progresso agregado de um lote.
///
/// <para>
/// Velocidade por media movel exponencial: media aritmetica de velocidades pula
/// a cada troca de arquivo e faz a UI "pular". ETA fica nulo ate duas amostras —
/// ETA calculado no primeiro pacote e chute, e chute na UI e mentira.
/// </para>
/// </summary>
internal sealed class DownloadProgressTracker
{
    private const long ReportIntervalMilliseconds = 250;

    private readonly object _gate = new();
    private readonly DownloadOptions _options;
    private readonly IProgress<DownloadProgressReport>? _progress;
    private readonly DateTimeOffset _startedAt;
    private readonly int _filesTotal;
    private readonly long _bytesTotal;

    private long _bytesCompleted;
    private long _bytesInFlight;
    private int _filesCompleted;
    private double _bytesPerSecond;
    private long _sampleBytes;
    private DateTimeOffset _sampleAt;
    private int _samples;
    private DateTimeOffset _lastReportAt = DateTimeOffset.MinValue;
    private string? _currentFile;

    public DownloadProgressTracker(
        IReadOnlyList<DownloadRequest> requests,
        DownloadOptions options,
        IProgress<DownloadProgressReport>? progress)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(options);

        _options = options;
        _progress = progress;
        _filesTotal = requests.Count;
        _bytesTotal = requests.Sum(static request => Math.Max(0, request.ExpectedSize));
        _startedAt = DateTimeOffset.UtcNow;
        _sampleAt = _startedAt;
    }

    public void OnFileStarted(string displayName)
    {
        lock (_gate)
        {
            _currentFile = displayName;
        }
    }

    public void OnBytes(long bytes)
    {
        DownloadProgressReport? report;
        lock (_gate)
        {
            _bytesInFlight += bytes;
            report = _progress is not null && ShouldReport(DateTimeOffset.UtcNow, force: false)
                ? BuildReport(DateTimeOffset.UtcNow)
                : null;
        }

        if (report is not null)
        {
            _progress?.Report(report);
        }
    }

    public void OnFileFinished(long accountedBytes, long bytesRead)
    {
        DownloadProgressReport? report;
        lock (_gate)
        {
            _bytesCompleted += accountedBytes;
            _bytesInFlight = Math.Max(0, _bytesInFlight - bytesRead);
            _filesCompleted++;
            _currentFile = null;
            report = _progress is null ? null : BuildReport(DateTimeOffset.UtcNow, force: true);
        }

        if (report is not null)
        {
            _progress?.Report(report);
        }
    }

    public void ReportNow()
    {
        DownloadProgressReport? report;
        lock (_gate)
        {
            report = _progress is null ? null : BuildReport(DateTimeOffset.UtcNow, force: true);
        }

        if (report is not null)
        {
            _progress?.Report(report);
        }
    }

    private bool ShouldReport(DateTimeOffset now, bool force) =>
        force || (now - _lastReportAt).TotalMilliseconds >= ReportIntervalMilliseconds;

    private DownloadProgressReport BuildReport(DateTimeOffset now, bool force = false)
    {
        var currentBytes = _bytesCompleted + _bytesInFlight;
        var elapsed = (now - _sampleAt).TotalSeconds;

        if (elapsed >= 0.25)
        {
            var delta = currentBytes - _sampleBytes;
            if (delta > 0)
            {
                var instantaneous = delta / elapsed;
                _bytesPerSecond = _options.SpeedSmoothingFactor * instantaneous +
                                  (1 - _options.SpeedSmoothingFactor) * _bytesPerSecond;
                _samples++;
            }

            _sampleBytes = currentBytes;
            _sampleAt = now;
        }

        TimeSpan? eta = null;
        var remaining = _bytesTotal - currentBytes;
        if (_samples >= 2 && _bytesPerSecond > 1 && remaining > 0)
        {
            eta = TimeSpan.FromSeconds(remaining / _bytesPerSecond);
        }

        if (force || (now - _lastReportAt).TotalMilliseconds >= ReportIntervalMilliseconds)
        {
            _lastReportAt = now;
        }

        return new DownloadProgressReport
        {
            FilesCompleted = _filesCompleted,
            FilesTotal = _filesTotal,
            BytesCompleted = currentBytes,
            BytesTotal = Math.Max(_bytesTotal, currentBytes),
            BytesPerSecond = Math.Round(_bytesPerSecond, 2),
            EstimatedTimeRemaining = eta,
            CurrentFile = _currentFile,
        };
    }
}
