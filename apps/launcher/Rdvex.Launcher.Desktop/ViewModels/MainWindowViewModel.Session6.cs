using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Infrastructure.Paths;
using Rdvex.Launcher.Core.Infrastructure.Settings;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Sessao 6: configuracoes persistidas, selecao de Java e downloads observaveis.
/// </summary>
public partial class MainWindowViewModel
{
    public const string GitHubRepositoryUrl = "https://github.com/Rudson2225/Rdvex-Launcher";
    private const int CompletedDownloadsLimit = 20;

    private ILauncherSettingsStore _settingsStore = null!;
    private LauncherSettings _settings = new();
    private string _defaultDataDirectory = string.Empty;
    private DownloadItemViewModel? _activeDownload;
    private bool _suppressJavaSelectionPersist;
    private double _minRamGb = 1;
    private double _maxRamGb = 4;

    public string AppVersionText { get; private set; } = "v1.0.0";

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Propriedade vinculada via XAML; o binding exige membro de instancia.")]
    public string GitHubUrl => GitHubRepositoryUrl;

    public string DataDirectory => _paths.RootDirectory;

    public string LogsDirectory => _paths.LogsDirectory;

    public ObservableCollection<DownloadItemViewModel> ActiveDownloads { get; } = new();

    public ObservableCollection<DownloadRecordViewModel> CompletedDownloads { get; } = new();

    public ObservableCollection<JavaRuntimeItemViewModel> JavaRuntimes { get; } = new();

    public bool HasActiveDownloads => ActiveDownloads.Count > 0;

    public bool HasCompletedDownloads => CompletedDownloads.Count > 0;

    public bool HasMultipleJavaRuntimes => JavaRuntimes.Count > 1;

    public string MinRamLabel => $"Mín. {FormatGb(_minRamGb)}";

    public string MaxRamLabel => $"Máx. {FormatGb(_maxRamGb)}";

    public string RamLabel => $"{FormatGb(_minRamGb)} – {FormatGb(_maxRamGb)}";

    /// <summary>Memoria inicial (-Xms) em GB. Clampa em 1..16 e nunca passa da maxima.</summary>
    public double MinRamGb
    {
        get => _minRamGb;
        set
        {
            var clamped = ClampGb(value);
            if (!SetProperty(ref _minRamGb, clamped))
            {
                return;
            }

            if (_minRamGb > _maxRamGb)
            {
                _maxRamGb = _minRamGb;
                OnPropertyChanged(nameof(MaxRamGb));
            }

            RaiseRamLabels();
            PersistSettings();
        }
    }

    /// <summary>Memoria maxima (-Xmx) em GB. Clampa em 1..16 e nunca fica abaixo da minima.</summary>
    public double MaxRamGb
    {
        get => _maxRamGb;
        set
        {
            var clamped = ClampGb(value);
            if (!SetProperty(ref _maxRamGb, clamped))
            {
                return;
            }

            if (_maxRamGb < _minRamGb)
            {
                _minRamGb = _maxRamGb;
                OnPropertyChanged(nameof(MinRamGb));
            }

            RaiseRamLabels();
            PersistSettings();
        }
    }

    [ObservableProperty]
    private JavaRuntimeItemViewModel? _selectedJavaRuntime;

    /// <summary>Feedback local da aba Configurações (o StatusMessage global só aparece em Instâncias).</summary>
    [ObservableProperty]
    private string _settingsStatus = "Nenhuma alteração pendente.";

    partial void OnSelectedJavaRuntimeChanged(JavaRuntimeItemViewModel? value) => ApplyJavaSelection();

    /// <summary>Carrega preferencias e liga inicializacao dos labels; chamado pelo construtor.</summary>
    private void InitializeSettings(ILauncherSettingsStore? settingsStore, IPlatform? platform)
    {
        _settingsStore = settingsStore ?? new JsonLauncherSettingsStore();
        _settings = _settingsStore.Load();
        _minRamGb = ClampGb(_settings.MinMemoryMb / 1024d);
        _maxRamGb = ClampGb(_settings.MaxMemoryMb / 1024d);
        if (_minRamGb > _maxRamGb)
        {
            _maxRamGb = _minRamGb;
        }

        _defaultDataDirectory = platform is null
            ? string.Empty
            : new DefaultPathProvider(platform).RootDirectory;

        AppVersionText = ResolveAppVersion();

        ActiveDownloads.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasActiveDownloads));
        CompletedDownloads.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasCompletedDownloads));
    }

    /// <summary>
    /// Grava a raiz de dados customizada. A troca so vale no proximo inicio, entao
    /// aqui apenas persiste e avisa; caminho igual ao padrao vira null.
    /// </summary>
    public bool SetDataDirectory(string path)
    {
        var trimmed = path?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            ReportUiError("Informe um diretório de dados válido.");
            return false;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(trimmed);
        }
        catch (Exception ex)
        {
            ReportUiError($"Diretório inválido: {ex.Message}");
            return false;
        }

        var overridePath = normalized;
        if (_defaultDataDirectory.Length > 0 && PathsEqual(normalized, _defaultDataDirectory))
        {
            overridePath = string.Empty;
        }

        try
        {
            _settings = _settings with
            {
                DataDirectoryOverride = overridePath.Length == 0 ? null : overridePath,
            };
            _settingsStore.Save(_settings);
            StatusMessage = "Diretório salvo. Reinicie o launcher para aplicar.";

            var savedDirectory = overridePath.Length == 0
                ? (_defaultDataDirectory.Length > 0 ? _defaultDataDirectory : normalized)
                : overridePath;
            SettingsStatus =
                $"Diretório salvo: {savedDirectory}. Reinicie o launcher para aplicar; " +
                $"as instâncias existentes continuam em {_paths.RootDirectory}.";
            OnPropertyChanged(nameof(DataDirectory));
            return true;
        }
        catch (Exception ex)
        {
            SettingsStatus = $"Não foi possível salvar o diretório: {ex.Message}";
            ReportUiError($"Não foi possível salvar o diretório: {ex.Message}");
            return false;
        }
    }

    [RelayCommand]
    private void OpenGitHub()
    {
        try
        {
            Process.Start(new ProcessStartInfo(GitHubUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ReportUiError($"Não foi possível abrir o GitHub: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            Process.Start(new ProcessStartInfo(_paths.LogsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ReportUiError($"Não foi possível abrir a pasta de logs: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ Java

    private void ApplyJavaSelection()
    {
        if (SelectedJavaRuntime is { } runtime)
        {
            HasJava = true;
            if (runtime.MajorVersion > 0)
            {
                JavaStatusText = runtime.VendorDisplay.Length > 0
                    ? $"Java {runtime.MajorVersion} selecionado ({runtime.VendorDisplay})"
                    : $"Java {runtime.MajorVersion} selecionado";
            }
            else
            {
                JavaStatusText = $"Java manual selecionado ({runtime.ExecutablePath})";
            }
        }
        else
        {
            HasJava = false;
            JavaStatusText = "Nenhum Java encontrado. Instale o Java 21 para jogar.";
        }

        OnPropertyChanged(nameof(HasMultipleJavaRuntimes));

        if (!_suppressJavaSelectionPersist && SelectedJavaRuntime is { } chosen)
        {
            PersistJavaSelection(chosen);
        }
    }

    /// <summary>Grava a escolha do usuário; o load inicial usa a flag para não fixar o "melhor" Java.</summary>
    private void PersistJavaSelection(JavaRuntimeItemViewModel runtime)
    {
        if (PathsEqual(_settings.JavaExecutableOverride, runtime.ExecutablePath))
        {
            return;
        }

        try
        {
            _settings = _settings with { JavaExecutableOverride = runtime.ExecutablePath };
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            ReportUiError($"Não foi possível salvar a seleção de Java: {ex.Message}");
        }
    }

    /// <summary>Override persistido, senao o runtime de maior major (o primeiro em empate).</summary>
    private JavaRuntimeItemViewModel? FindPreferredJavaRuntime()
    {
        var overridePath = _settings.JavaExecutableOverride;
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            var matched = JavaRuntimes.FirstOrDefault(runtime => PathsEqual(runtime.ExecutablePath, overridePath));
            if (matched is not null)
            {
                return matched;
            }
        }

        JavaRuntimeItemViewModel? best = null;
        foreach (var runtime in JavaRuntimes)
        {
            if (best is null || runtime.MajorVersion > best.MajorVersion)
            {
                best = runtime;
            }
        }

        return best;
    }

    /// <summary>
    /// Seleciona um java.exe/java manual. O file picker fica no code-behind.
    /// Retorna false (e reporta no banner) quando o caminho nao e um java valido.
    /// </summary>
    public bool SelectJavaExecutable(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            ReportUiError("Informe o caminho do executável java.");
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(executablePath.Trim());
            var fileName = Path.GetFileName(fullPath);
            var isJavaName =
                fileName.Equals("java", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("java.exe", StringComparison.OrdinalIgnoreCase);

            if (!isJavaName)
            {
                ReportUiError("Selecione o executável 'java' ou 'java.exe'.");
                return false;
            }

            if (!File.Exists(fullPath))
            {
                ReportUiError($"Executável Java não encontrado: {fullPath}");
                return false;
            }

            var item = JavaRuntimes.FirstOrDefault(runtime => PathsEqual(runtime.ExecutablePath, fullPath));
            if (item is null)
            {
                item = new JavaRuntimeItemViewModel(fullPath);
                JavaRuntimes.Add(item);
                OnPropertyChanged(nameof(HasMultipleJavaRuntimes));
            }

            _settings = _settings with { JavaExecutableOverride = fullPath };
            _settingsStore.Save(_settings);
            SelectedJavaRuntime = item;
            return true;
        }
        catch (Exception ex)
        {
            ReportUiError($"Não foi possível selecionar o Java: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------- Downloads

    /// <summary>
    /// Executa uma instalacao com item de download observavel e cancelamento.
    /// Retorna false quando cancelada; falhas continuam propagando para o chamador.
    /// </summary>
    private async Task<bool> RunTrackedInstallAsync(
        string name,
        string detail,
        Func<IProgress<InstallProgressEvent>, CancellationToken, Task> install)
    {
        using var cancellation = new CancellationTokenSource();
        var item = new DownloadItemViewModel(name, detail, cancellation.Cancel);
        ActiveDownloads.Add(item);
        _activeDownload = item;

        try
        {
            var progress = new Progress<InstallProgressEvent>(e => Post(() => ApplyInstallProgress(e)));
            await install(progress, cancellation.Token);
            FinishDownload(item, "Concluído");
            return true;
        }
        catch (OperationCanceledException)
        {
            FinishDownload(item, "Cancelado");
            InstallStatus = "Cancelado";
            ResetProgress();
            AddLog($"Instalação cancelada: {name}");
            return false;
        }
        catch
        {
            FinishDownload(item, "Falhou");
            throw;
        }
        finally
        {
            ActiveDownloads.Remove(item);
            if (ReferenceEquals(_activeDownload, item))
            {
                _activeDownload = null;
            }
        }
    }

    private void FinishDownload(DownloadItemViewModel item, string status)
    {
        item.MarkFinished(status);
        CompletedDownloads.Insert(0, new DownloadRecordViewModel(
            item.Name,
            item.Detail,
            status,
            DateTimeOffset.Now));

        while (CompletedDownloads.Count > CompletedDownloadsLimit)
        {
            CompletedDownloads.RemoveAt(CompletedDownloads.Count - 1);
        }
    }

    /// <summary>Espelha o progresso ja calculado nos campos da tela para o item ativo.</summary>
    private void UpdateActiveDownloadProgress()
    {
        if (_activeDownload is not { } item)
        {
            return;
        }

        item.SetProgress(InstallProgressPct);
        item.SpeedText = DownloadSpeedText;
        item.EtaText = EtaText;
        item.StatusText = InstallStatus;
        if (!string.IsNullOrEmpty(CurrentFileText))
        {
            item.Detail = CurrentFileText;
        }
    }

    // ------------------------------------------------------------ auxiliares

    private void PersistSettings()
    {
        try
        {
            _settings = _settings with
            {
                MinMemoryMb = MbFromGb(_minRamGb),
                MaxMemoryMb = MbFromGb(_maxRamGb),
            };
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            ReportUiError($"Não foi possível salvar as configurações: {ex.Message}");
        }
    }

    private void RaiseRamLabels()
    {
        OnPropertyChanged(nameof(MinRamLabel));
        OnPropertyChanged(nameof(MaxRamLabel));
        OnPropertyChanged(nameof(RamLabel));
    }

    private static double ClampGb(double value) =>
        double.IsNaN(value) ? 1d : Math.Clamp(value, 1d, 16d);

    private static int MbFromGb(double gb) => (int)Math.Round(gb * 1024d);

    private static string FormatGb(double gb) => gb.ToString("0.##", PtBr) + " GB";

    private static bool PathsEqual(string? left, string? right) =>
        !string.IsNullOrEmpty(left) &&
        !string.IsNullOrEmpty(right) &&
        string.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string ResolveAppVersion()
    {
        var informational = typeof(MainWindowViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        var version = informational?.Split('+')[0];
        if (string.IsNullOrWhiteSpace(version))
        {
            version = "1.0.0";
        }

        return version.StartsWith('v') ? version : "v" + version;
    }
}
