using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Abstractions.News;
using Rdvex.Launcher.Core.Abstractions.Servers;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Infrastructure.Logging;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Sessão 4: onboarding de Java, import de manifest/.mrpack, progresso com
/// velocidade/ETA, status de execução por instância e abertura do log.
/// </summary>
public partial class MainWindowViewModel : IDisposable
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly Uri JavaDownloadUri = new("https://adoptium.net/temurin/releases/");

    private readonly HttpClient _http;
    private readonly FileLauncherLog _log;
    private readonly ManifestService _manifests = new();
    private readonly IDisposable _eventSubscription;
    private readonly bool _ownsHttpClient;
    private readonly IInstanceSettingsStore? _instanceSettingsStore;

    private DispatcherTimer? _statusTimer;
    private int _refreshingStatuses;
    private bool _initialized;
    private bool _statusErrorLogged;
    private bool _disposed;

    // Fallback de velocidade/ETA enquanto o Core só publica InstallProgressEvent.
    private long _progressBytes;
    private DateTime _progressAt = DateTime.MinValue;
    private double _derivedSpeed;
    private bool _hasDownloadProgress;

    // HttpClient, store e plataforma sao opcionais para nao quebrar chamadas
    // manuais; o DI registra store e IPlatform e injeta os dois.
    public MainWindowViewModel(
        LauncherCore core,
        ILauncherEventBus events,
        IPathProvider paths,
        FileLauncherLog log,
        HttpClient? httpClient = null,
        ILauncherSettingsStore? settingsStore = null,
        IPlatform? platform = null,
        INewsService? newsService = null,
        IServerDirectoryService? serverDirectoryService = null,
        IInstanceSettingsStore? instanceSettingsStore = null)
    {
        _core = core;
        _events = events;
        _paths = paths;
        _log = log;
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _newsService = newsService;
        _serverDirectoryService = serverDirectoryService;
        _instanceSettingsStore = instanceSettingsStore;
        InitializeSettings(settingsStore, platform);
        _eventSubscription = _events.Subscribe(OnCoreEvent);
        InitializeSession9();
    }

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _javaStatusText = "Verificando Java...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsJavaDownload))]
    private bool _hasJava;

    public bool NeedsJavaDownload => !HasJava;

    [ObservableProperty]
    private string _manifestUrl = string.Empty;

    [ObservableProperty]
    private double _progressFraction;

    [ObservableProperty]
    private string _downloadSpeedText = string.Empty;

    [ObservableProperty]
    private string _etaText = string.Empty;

    [ObservableProperty]
    private string _currentFileText = string.Empty;

    [ObservableProperty]
    private string _filesProgressText = string.Empty;

    /// <summary>Chamar no <c>Opened</c> da janela. Idempotente.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        BeginLoading();
        ClearError();
        StatusMessage = "Carregando instâncias...";

        try
        {
            await ReloadInstancesAsync();
            await LoadJavaAsync();
            await RefreshRuntimeStatusesAsync();
            _ = LoadSession7PanelsAsync();

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _statusTimer.Tick += OnStatusTimerTick;
            _statusTimer.Start();

            StatusMessage = "Pronto";
        }
        finally
        {
            EndLoading();
        }
    }

    /// <summary>Importa um .mrpack ou um manifest .json local. Chamado pelo file picker do code-behind.</summary>
    public async Task ImportMrpackAsync(string archivePath)
    {
        if (IsInstalling)
        {
            return;
        }

        ClearError();
        IsInstalling = true;
        InstallStatus = "Importando arquivo...";
        ResetProgress();

        try
        {
            LauncherManifest manifest;
            if (archivePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                manifest = _manifests.Parse(await File.ReadAllTextAsync(archivePath));
            }
            else
            {
                manifest = MrpackImportService.Import(archivePath, _manifests);
                // O .mrpack descreve só os arquivos do pack; base Minecraft e
                // loader teriam que vir do backend, que ainda não os fornece.
                AddLog("Limitação: .mrpack importa apenas os arquivos do pack; Minecraft base e loader não são instalados.");
            }

            _manifests.EnsureValid(manifest);
            AddLog($"Importado '{Path.GetFileName(archivePath)}': {manifest.InstanceName} (MC {manifest.MinecraftVersion}, {manifest.Loader}).");
            await InstallManifestAsync(manifest);
        }
        catch (Exception ex)
        {
            InstallStatus = "Erro";
            SetError($"Falha ao importar arquivo: {ex.Message}");
        }
        finally
        {
            IsInstalling = false;
        }
    }

    /// <summary>Espelho para o code-behind reportar falhas do file picker no banner.</summary>
    public void ReportUiError(string message) => SetError(message);

    /// <summary>
    /// Monta o contexto de lançamento com os overrides da instância sobre as
    /// preferências globais. Retorna null (já reportando no banner) quando a
    /// faixa de memória ficaria invertida.
    /// </summary>
    internal async Task<InstanceLaunchContext?> BuildLaunchContextAsync(
        InstanceItem item,
        string? additionalArguments,
        CancellationToken cancellationToken = default)
    {
        var instanceSettings = _instanceSettingsStore is null
            ? null
            : await _instanceSettingsStore.LoadAsync(item.Manifest.InstanceId, cancellationToken);

        var minimum = instanceSettings?.MinMemoryMb ?? MbFromGb(MinRamGb);
        var maximum = instanceSettings?.MaxMemoryMb ?? MbFromGb(MaxRamGb);
        if (minimum > maximum)
        {
            ReportUiError(
                $"Memória mínima ({minimum} MB) maior que a máxima ({maximum} MB) da instância '{item.Name}'.");
            return null;
        }

        var arguments = instanceSettings?.AdditionalJvmArguments;
        if (!string.IsNullOrWhiteSpace(additionalArguments))
        {
            arguments = string.IsNullOrWhiteSpace(arguments)
                ? additionalArguments
                : arguments + " " + additionalArguments;
        }

        return new InstanceLaunchContext
        {
            InstanceId = item.Manifest.InstanceId,
            InstanceName = item.Manifest.InstanceName,
            Manifest = item.Manifest,
            JavaPath = instanceSettings?.JavaExecutablePath
                ?? SelectedJavaRuntime?.ExecutablePath
                ?? _settings.JavaExecutableOverride,
            AdditionalArguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments,
            MinimumMemoryMb = minimum,
            MaximumMemoryMb = maximum,
        };
    }

    [RelayCommand]
    private void OpenLog()
    {
        var path = _log.CurrentLogFilePath;
        try
        {
            if (!File.Exists(path))
            {
                AddLog($"Arquivo de log ainda não existe: {path}");
                return;
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Fallback: o caminho vai para o painel de registros.
            AddLog($"Não foi possível abrir o log. Caminho: {path} ({ex.Message})");
        }
    }

    [RelayCommand]
    private void OpenJavaDownload()
    {
        try
        {
            Process.Start(new ProcessStartInfo(JavaDownloadUri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetError($"Não foi possível abrir o site do Java: {ex.Message}");
        }
    }

    /// <summary>
    /// Manifest só por https: ele decide jars, URLs e hashes, então http comum
    /// permite MITM trocar conteúdo. Loopback fica liberado para dev.
    /// </summary>
    internal static bool IsAllowedManifestUrl(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

    [RelayCommand]
    private async Task AddManifestFromUrlAsync()
    {
        if (IsInstalling)
        {
            return;
        }

        ClearError();
        var url = ManifestUrl?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            SetError("Informe uma URL http(s) válida do manifest JSON.");
            return;
        }

        if (!IsAllowedManifestUrl(uri))
        {
            SetError("Por segurança, o manifest deve usar https (http só é aceito em localhost).");
            return;
        }

        IsInstalling = true;
        InstallStatus = "Baixando manifest...";
        ResetProgress();

        try
        {
            // O cliente HTTP do host usa Timeout.InfiniteTimeSpan; o prazo do
            // metadata é curto e local a esta requisição.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var json = await _http.GetStringAsync(uri, timeout.Token);
            var manifest = _manifests.Parse(json);
            _manifests.EnsureValid(manifest);

            await InstallManifestAsync(manifest);
            ManifestUrl = string.Empty;
        }
        catch (OperationCanceledException)
        {
            InstallStatus = "Erro";
            SetError("Tempo esgotado ao baixar o manifest.");
        }
        catch (Exception ex)
        {
            InstallStatus = "Erro";
            SetError($"Falha ao adicionar modpack: {ex.Message}");
        }
        finally
        {
            IsInstalling = false;
        }
    }

    [RelayCommand]
    private async Task StopInstanceAsync(InstanceItem? item)
    {
        if (item is null)
        {
            return;
        }

        ClearError();
        try
        {
            var stopped = await _core.StopInstanceAsync(item.Manifest.InstanceId, CancellationToken.None);
            AddLog(stopped
                ? $"Instância '{item.Name}' encerrada."
                : $"'{item.Name}' já estava parada.");
            await RefreshRuntimeStatusesAsync();
        }
        catch (Exception ex)
        {
            SetError($"Falha ao parar '{item.Name}': {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task VerifyInstanceAsync(InstanceItem? item)
    {
        if (item is null)
        {
            return;
        }

        ClearError();
        try
        {
            StatusMessage = $"Verificando {item.Name}...";
            var report = await _core.VerifyAsync(
                item.Manifest.InstanceId,
                new VerificationOptions { VerifyHashes = true },
                CancellationToken.None);

            item.LastVerified = DateTimeOffset.Now;
            item.IsHealthy = report.IsHealthy;
            item.ProblemCount = report.RepairableCount;

            AddLog(report.IsHealthy
                ? $"Verificação OK ({report.CheckedCount} arquivo(s)): {item.Name}"
                : $"Verificação de '{item.Name}': {report.RepairableCount} arquivo(s) com problema.");
        }
        catch (Exception ex)
        {
            SetError($"Falha na verificação: {ex.Message}");
        }
    }

    private async Task LoadJavaAsync()
    {
        try
        {
            var runtimes = await _core.ListJavaRuntimesAsync(CancellationToken.None);
            _suppressJavaSelectionPersist = true;
            try
            {
                JavaRuntimes.Clear();
                foreach (var runtime in runtimes)
                {
                    JavaRuntimes.Add(new JavaRuntimeItemViewModel(runtime));
                }

                OnPropertyChanged(nameof(HasMultipleJavaRuntimes));

                var selected = FindPreferredJavaRuntime();
                if (selected is null)
                {
                    SelectedJavaRuntime = null;
                    AddLog("Java: nenhum runtime encontrado.");
                    return;
                }

                SelectedJavaRuntime = selected;
                AddLog($"Java selecionado: {selected.DisplayText}");
            }
            finally
            {
                _suppressJavaSelectionPersist = false;
            }
        }
        catch (Exception ex)
        {
            SelectedJavaRuntime = null;
            AddLog($"Falha ao detectar Java: {ex.Message}");
        }
    }

    private async Task InstallManifestAsync(LauncherManifest manifest)
    {
        InstallStatus = $"Instalando '{manifest.InstanceName}'...";
        var completed = await RunTrackedInstallAsync(
            manifest.InstanceName,
            $"Instalando {manifest.InstanceName}",
            (progress, cancellationToken) => _core.InstallAsync(
                new InstallRequest { Manifest = manifest, OverwriteExisting = false },
                progress,
                cancellationToken));

        if (!completed)
        {
            return;
        }

        ProgressFraction = 1;
        InstallProgressPct = 100;
        InstallStatus = "Instalação concluída";
        AddLog($"Instância '{manifest.InstanceName}' instalada.");

        await ReloadInstancesAsync();
        await RefreshRuntimeStatusesAsync();
    }

    private async void OnStatusTimerTick(object? sender, EventArgs e)
    {
        if (_initialized && !_disposed)
        {
            await RefreshRuntimeStatusesAsync();
        }
    }

    /// <summary>Lê o status de execução de todas as instâncias sem sobrepor chamadas.</summary>
    private async Task RefreshRuntimeStatusesAsync()
    {
        if (Interlocked.Exchange(ref _refreshingStatuses, 1) == 1)
        {
            return;
        }

        try
        {
            var statuses = await _core.GetRuntimeStatusesAsync(CancellationToken.None);
            var byId = new Dictionary<string, InstanceRuntimeStatus>(StringComparer.Ordinal);
            foreach (var status in statuses)
            {
                byId[status.InstanceId] = status;
            }

            foreach (var item in Instances)
            {
                item.ApplyRuntimeStatus(byId.TryGetValue(item.Manifest.InstanceId, out var status)
                    ? status
                    : new InstanceRuntimeStatus { InstanceId = item.Manifest.InstanceId, IsRunning = false });
            }

            _statusErrorLogged = false;
        }
        catch (Exception ex)
        {
            // O timer não pode martelar o log a cada 4 s com o mesmo erro.
            if (!_statusErrorLogged)
            {
                _statusErrorLogged = true;
                AddLog($"Não foi possível atualizar o status de execução: {ex.Message}");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _refreshingStatuses, 0);
        }
    }

    private void OnCoreEvent(LauncherEvent notification)
    {
        if (_disposed)
        {
            return;
        }

        switch (notification)
        {
            case DownloadProgressEvent download:
                Post(() =>
                {
                    if (!_disposed)
                    {
                        ApplyDownloadProgress(download);
                    }
                });
                break;
            case LauncherErrorEvent error:
                Post(() =>
                {
                    if (!_disposed)
                    {
                        SetError(error.Message);
                    }
                });
                break;
        }
    }

    private void ApplyInstallProgress(InstallProgressEvent progress)
    {
        if (progress.FilesTotal > 0)
        {
            FilesProgressText = $"{progress.FilesCompleted}/{progress.FilesTotal} arquivos";
        }

        if (progress.BytesTotal > 0)
        {
            ProgressFraction = Math.Clamp((double)progress.BytesCompleted / progress.BytesTotal, 0d, 1d);
        }
        else if (progress.FilesTotal > 0)
        {
            ProgressFraction = Math.Clamp((double)progress.FilesCompleted / progress.FilesTotal, 0d, 1d);
        }

        if (progress.Stage == OperationStage.Downloading && !_hasDownloadProgress)
        {
            ApplyDerivedSpeed(progress);
        }

        InstallProgressPct = (int)Math.Round(ProgressFraction * 100);
        if (!string.IsNullOrEmpty(progress.CurrentFile))
        {
            CurrentFileText = progress.CurrentFile;
        }

        InstallStatus = progress.Stage switch
        {
            OperationStage.Validating => "Validando manifest...",
            OperationStage.Downloading => "Baixando arquivos...",
            OperationStage.Verifying => "Verificando hashes...",
            OperationStage.Staging => "Preparando instância...",
            OperationStage.Committing => "Finalizando instalação...",
            OperationStage.Completed => "Instalação concluída",
            OperationStage.RolledBack => "Instalação revertida",
            _ => InstallStatus,
        };

        UpdateActiveDownloadProgress();
    }

    private void ApplyDownloadProgress(DownloadProgressEvent progress)
    {
        _hasDownloadProgress = true;
        ProgressFraction = progress.Fraction;
        InstallProgressPct = (int)Math.Round(progress.Fraction * 100);
        DownloadSpeedText = FormatSpeed(progress.BytesPerSecond);

        EtaText = progress.EstimatedTimeRemaining is { } eta && eta > TimeSpan.Zero
            ? $"restam {FormatEta(eta)}"
            : string.Empty;

        if (!string.IsNullOrEmpty(progress.CurrentFile))
        {
            CurrentFileText = progress.CurrentFile;
        }

        if (progress.FilesTotal > 0)
        {
            FilesProgressText = $"{progress.FilesCompleted}/{progress.FilesTotal} arquivos";
        }

        UpdateActiveDownloadProgress();
    }

    private void ResetProgress()
    {
        ProgressFraction = 0;
        InstallProgressPct = 0;
        DownloadSpeedText = string.Empty;
        EtaText = string.Empty;
        CurrentFileText = string.Empty;
        FilesProgressText = string.Empty;
        _progressBytes = 0;
        _progressAt = DateTime.MinValue;
        _derivedSpeed = 0;
        _hasDownloadProgress = false;
    }

    // shortcut: o Core ainda não publica DownloadProgressEvent; até publicar,
    // estima velocidade/ETA amostrando InstallProgressEvent (janela de 0,5 s).
    private void ApplyDerivedSpeed(InstallProgressEvent progress)
    {
        var now = DateTime.UtcNow;
        if (_progressAt != DateTime.MinValue && progress.BytesCompleted > _progressBytes)
        {
            var seconds = (now - _progressAt).TotalSeconds;
            if (seconds >= 0.5)
            {
                var instant = (progress.BytesCompleted - _progressBytes) / seconds;
                _derivedSpeed = _derivedSpeed <= 0 ? instant : (_derivedSpeed * 0.7) + (instant * 0.3);
                DownloadSpeedText = FormatSpeed(_derivedSpeed);

                if (_derivedSpeed > 0 && progress.BytesTotal > progress.BytesCompleted)
                {
                    var remaining = TimeSpan.FromSeconds((progress.BytesTotal - progress.BytesCompleted) / _derivedSpeed);
                    EtaText = $"restam {FormatEta(remaining)}";
                }
            }
        }

        _progressBytes = progress.BytesCompleted;
        _progressAt = now;
    }

    private void SetError(string message)
    {
        ErrorMessage = message;
        HasError = true;
        AddLog(message);
    }

    private void ClearError()
    {
        HasError = false;
        ErrorMessage = string.Empty;
    }

    private static void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return string.Empty;
        }

        if (bytesPerSecond >= 1024d * 1024d)
        {
            return (bytesPerSecond / (1024d * 1024d)).ToString("0.0", PtBr) + " MB/s";
        }

        if (bytesPerSecond >= 1024d)
        {
            return (bytesPerSecond / 1024d).ToString("0", PtBr) + " KB/s";
        }

        return bytesPerSecond.ToString("0", PtBr) + " B/s";
    }

    private static string FormatEta(TimeSpan eta)
    {
        if (eta.TotalHours >= 1)
        {
            return $"{(int)eta.TotalHours}h {eta.Minutes:00}m";
        }

        if (eta.TotalMinutes >= 1)
        {
            return $"{(int)eta.TotalMinutes}m {eta.Seconds:00}s";
        }

        return $"{Math.Max(1, eta.Seconds)}s";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_statusTimer is not null)
        {
            _statusTimer.Stop();
            _statusTimer.Tick -= OnStatusTimerTick;
        }

        _eventSubscription.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }

        GC.SuppressFinalize(this);
    }
}

public partial class InstanceItem
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RuntimeStatusText))]
    [NotifyPropertyChangedFor(nameof(CanLaunch))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RuntimeStatusText))]
    private int? _processId;

    public bool CanLaunch => !IsRunning;

    public bool CanStop => IsRunning;

    public string RuntimeStatusText => IsRunning
        ? (ProcessId is { } pid ? $"Rodando (PID {pid})" : "Rodando")
        : "Parado";

    public string HealthText => LastVerified is null
        ? "Saúde: não verificado"
        : IsHealthy
            ? "✓ Saudável"
            : ProblemCount > 0
                ? $"⚠ {ProblemCount} arquivo(s) com problema"
                : "⚠ Problema";

    public void ApplyRuntimeStatus(InstanceRuntimeStatus status)
    {
        IsRunning = status.IsRunning;
        ProcessId = status.ProcessId;
    }
}
