using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Desktop.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly LauncherCore _core;
    private readonly ILauncherEventBus _events;
    private readonly IPathProvider _paths;
    private int _isLoadingDepth;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _statusMessage = "Iniciando...";

    [ObservableProperty]
    private ObservableCollection<InstanceItem> _instances = new();

    [ObservableProperty]
    private InstanceItem? _selectedInstance;

    [ObservableProperty]
    private bool _isOperationRunning;

    [ObservableProperty]
    private string _operationStatus = string.Empty;

    [ObservableProperty]
    private double _operationProgress;

    [ObservableProperty]
    private InstanceItem? _selectedInstanceForLaunch;

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    private bool _isLaunching;

    [ObservableProperty]
    private string _installStatus = string.Empty;

    [ObservableProperty]
    private int _installProgressPct;

    public ObservableCollection<string> LogMessages { get; } = new();

    [ObservableProperty]
    private ObservableCollection<CatalogItem> _searchResults = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private CatalogItem? _selectedCatalogItem = null;

    [ObservableProperty]
    private ObservableCollection<VersionItem> _selectedVersions = new();

    [ObservableProperty]
    private VersionItem? _selectedVersion = null;

    [ObservableProperty]
    private bool _isSearching = false;

    [RelayCommand]
    private async Task SearchModpacksAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(SearchText))
            {
                AddLog("Texto de busca vazio.");
                return;
            }

            IsSearching = true;
            StatusMessage = "Consultando catálogo...";

            var query = new ModpackSearchQuery { Text = SearchText };
            var api = _core.Api;
            var result = api is null ? null : await api.SearchModpacksAsync(query, CancellationToken.None);

            if (result == null)
            {
                AddLog("API não configurada – não foi possível buscar modpacks.");
                StatusMessage = "Erro";
                IsSearching = false;
                return;
            }

            SearchResults = new ObservableCollection<CatalogItem>(
                result.Items.Select(m => new CatalogItem(m.Id, m.Name, m.Summary ?? string.Empty)));
        }
        catch (Exception ex)
        {
            AddLog($"Falha ao buscar modpacks: {ex.Message}");
            StatusMessage = "Erro";
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private async Task LoadVersionsAsync(CatalogItem? item)
    {
        if (item == null) return;

        try
        {
            StatusMessage = "Carregando versões...";
            var api = _core.Api;
            var versions = api is null ? null : await api.GetVersionsAsync(item.Id, CancellationToken.None);

            if (versions == null)
            {
                AddLog($"Versões não encontradas para {item.Id}");
                return;
            }

            SelectedVersions = new ObservableCollection<VersionItem>(
                versions.Select(v => new VersionItem(v.Id, v.Name, v.MinecraftVersion, v.LoaderVersion)));
        }
        catch (Exception ex)
        {
            AddLog($"Erro ao carregar versões: {ex.Message}");
            StatusMessage = "Erro";
        }
    }

    [RelayCommand]
    private async Task InstallFromCatalogAsync(VersionItem? version)
    {
        if (version == null || IsInstalling) return;

        ClearError();
        IsInstalling = true;
        InstallStatus = "Obtendo manifesto...";
        ResetProgress();

        try
        {
            StatusMessage = "Obtendo manifesto...";
            var manifest = await _core.FetchManifestAsync(version.Id, version.Id, CancellationToken.None);

            if (manifest == null)
            {
                AddLog("Manifesto nulo – nada a instalar.");
                return;
            }

            InstallStatus = $"Instalando '{version.Name}'...";
            var completed = await RunTrackedInstallAsync(
                version.Name,
                $"Instalando {version.Name}",
                (progress, cancellationToken) => _core.InstallAsync(
                    new Rdvex.Launcher.Core.Application.Instances.InstallRequest
                    {
                        Manifest = manifest,
                        OverwriteExisting = false,
                    },
                    progress,
                    cancellationToken));

            if (!completed)
            {
                return;
            }

            ProgressFraction = 1;
            InstallProgressPct = 100;
            InstallStatus = "Instalação concluída";
            StatusMessage = "Instalação concluída";
            AddLog("Modpack instalado com sucesso");
            await ReloadInstancesAsync();
        }
        catch (Exception ex)
        {
            AddLog($"Falha na instalação: {ex.Message}");
            StatusMessage = "Erro";
        }
        finally
        {
            IsInstalling = false;
        }
    }

    [RelayCommand]
    private async Task RepairInstanceAsync(InstanceItem? item)
    {
        if (item == null) return;

        ClearError();

        try
        {
            AddLog($"Iniciando reparo: {item.Name}");
            var result = await _core.RepairAsync(item.Manifest.InstanceId);

            if (result.Changed)
            {
                AddLog($"Reparo concluído: {result.RepairedFileCount} arquivo(s) reparado(s)");
            }
            else
            {
                AddLog("Reparo: nada a fazer");
            }

            if (result.UnrepairablePaths.Count > 0)
            {
                AddLog($"Arquivos irrecuperáveis: {result.UnrepairablePaths.Count}");
            }

            await ReloadInstancesAsync();
        }
        catch (Exception ex)
        {
            SetError($"Erro no reparo: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task InstallInstanceAsync(InstanceItem? item)
    {
        if (item == null || IsInstalling) return;

        ClearError();
        IsInstalling = true;
        InstallStatus = "Iniciando instalacao: " + item.Name;
        ResetProgress();

        try
        {
            var completed = await RunTrackedInstallAsync(
                item.Name,
                $"Instalando {item.Name}",
                (progress, cancellationToken) => _core.InstallAsync(
                    new Rdvex.Launcher.Core.Application.Instances.InstallRequest
                    {
                        Manifest = item.Manifest,
                        OverwriteExisting = false,
                    },
                    progress,
                    cancellationToken));

            if (!completed)
            {
                return;
            }

            ProgressFraction = 1;
            InstallProgressPct = 100;
            InstallStatus = "Instalacao concluida";
            await ReloadInstancesAsync();
        }
        catch (Exception ex)
        {
            InstallStatus = "Erro: " + ex.Message;
            SetError("Erro na instalação: " + ex.Message);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    [RelayCommand]
    private async Task LaunchInstanceAsync(InstanceItem? item)
    {
        if (item == null) return;

        ClearError();

        try
        {
            IsLaunching = true;
            OperationStatus = "Lançando: " + item.Name;
            OperationProgress = 0;
            IsOperationRunning = true;

            var launchContext = new Rdvex.Launcher.Core.Application.Instances.InstanceLaunchContext
            {
                InstanceId = item.Manifest.InstanceId,
                InstanceName = item.Manifest.InstanceName,
                Manifest = item.Manifest,
                // JavaPath espera o executável; a versão exigida já vem do manifest.
                JavaPath = SelectedJavaRuntime?.ExecutablePath ?? _settings.JavaExecutableOverride,
                AdditionalArguments = null,
                MinimumMemoryMb = MbFromGb(MinRamGb),
                MaximumMemoryMb = MbFromGb(MaxRamGb),
            };

            var launchResult = await _core.LaunchAsync(item.Manifest.InstanceId, launchContext, CancellationToken.None);

            IsLaunching = false;
            OperationProgress = 100;
            IsOperationRunning = false;

            if (launchResult.ErrorCode is null && launchResult.ProcessId is { } processId)
            {
                OperationStatus = "Lançamento OK (PID: " + processId + ")";
                AddLog("Lançamento bem-sucedido. PID: " + processId);
            }
            else
            {
                OperationStatus = "Erro: " + launchResult.ErrorCode;
                AddLog("Lançamento falhou: " + (launchResult.ErrorMessage ?? launchResult.ErrorCode?.ToString()));
            }

            await RefreshRuntimeStatusesAsync();
        }
        catch (Exception ex)
        {
            IsLaunching = false;
            OperationStatus = "Erro no lançamento: " + ex.Message;
            OperationProgress = 0;
            IsOperationRunning = false;
            SetError("Erro no lançamento: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenInstanceFolder(InstanceItem? item)
    {
        if (item == null) return;

        var instancePath = Path.Combine(_paths.InstancesDirectory, item.Manifest.InstanceId);
        try
        {
            System.Diagnostics.Process.Start("xdg-open", instancePath);
    }
        catch (Exception ex)
        {
            SetError($"Erro ao abrir pasta: {ex.Message}");
        }
    }

    private void AddLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        LogMessages.Insert(0, $"[{timestamp}] {message}");
        if (LogMessages.Count > 100)
        {
            LogMessages.RemoveAt(LogMessages.Count - 1);
        }
    }

    public record CatalogItem(string Id, string Name, string Description);

    public record VersionItem(string Id, string Name, string MinecraftVersion, string? LoaderVersion);

    [RelayCommand]
    private async Task ReloadInstancesAsync()
    {
        BeginLoading();
        try
        {
            AddLog("Recarregando lista de instâncias...");
            var manifests = await _core.ListInstancesAsync();
            var items = manifests.Select(m => new InstanceItem(m)).ToList();
            Instances.Clear();
            foreach (var item in items) Instances.Add(item);
            AddLog($"{Instances.Count} instância(s) carregada(s)");
        }
        catch (Exception ex)
        {
            AddLog($"Erro ao carregar instâncias: {ex.Message}");
        }
        finally
        {
            EndLoading();
        }
    }

    /// <summary>Contador de escopo: IsLoading só cai quando o último chamador sai.</summary>
    private void BeginLoading()
    {
        _isLoadingDepth++;
        IsLoading = true;
    }

    private void EndLoading()
    {
        if (_isLoadingDepth > 0 && --_isLoadingDepth == 0)
        {
            IsLoading = false;
        }
    }
}

public partial class InstanceItem : ObservableObject
{
    public InstanceItem(LauncherManifest manifest)
    {
        Manifest = manifest;
        Name = manifest.InstanceName;
        MinecraftVersion = manifest.MinecraftVersion;
        Loader = manifest.Loader;
        SizeBytes = manifest.TotalSize;
        LastVerified = manifest.LastVerifiedAt;
    }

    public LauncherManifest Manifest { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _minecraftVersion;

    [ObservableProperty]
    private string _loader;

    [ObservableProperty]
    private long _sizeBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HealthText))]
    [NotifyPropertyChangedFor(nameof(IsUnhealthy))]
    private DateTimeOffset? _lastVerified;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HealthText))]
    [NotifyPropertyChangedFor(nameof(IsUnhealthy))]
    private bool _isHealthy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HealthText))]
    private int _problemCount;

    /// <summary>Erro já verificado, inclusive com ProblemCount zerado (ex.: manifest ilegível).</summary>
    public bool IsUnhealthy => !IsHealthy && LastVerified is not null;

    public string SizeFormatted => SizeBytes >= 1_000_000_000
        ? $"{SizeBytes / 1_000_000_000.0:F1} GB"
        : $"{SizeBytes / 1_000_000.0:F0} MB";
}
