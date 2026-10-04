using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RedeNerd.Launcher.Core.Api;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Events;
using RedeNerd.Launcher.Core.Domain.Manifest;

namespace RedeNerd.Launcher.Desktop.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly LauncherCore _core;
    private readonly ILauncherEventBus _events;
    private readonly IPathProvider _paths;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _statusMessage = "Iniciando...";

    [ObservableProperty]
    private ObservableCollection<InstanceItem> _instances = [];

    [ObservableProperty]
    private InstanceItem? _selectedInstance;

    [ObservableProperty]
    private bool _isOperationRunning;

    [ObservableProperty]
    private string _operationStatus = string.Empty;

    [ObservableProperty]
    private double _operationProgress;

    public ObservableCollection<string> LogMessages { get; } = [];

    public MainWindowViewModel(LauncherCore core, ILauncherEventBus events, IPathProvider paths)
    {
        _core = core;
        _events = events;
        _paths = paths;

        // Assinar eventos do Core
        _events.Subscribe(OnCoreEvent);

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            StatusMessage = "Carregando instâncias...";
            await ReloadInstancesAsync();
            IsLoading = false;
            StatusMessage = "Pronto";
            AddLog("Launcher iniciado com sucesso");
        }
        catch (Exception ex)
        {
            IsLoading = false;
            StatusMessage = $"Erro: {ex.Message}";
            AddLog($"Erro na inicialização: {ex.Message}");
        }
    }

    private void OnCoreEvent(LauncherEvent evt)
    {
        // UI thread marshaling via Avalonia's dispatcher
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            switch (evt)
            {
                case InstallProgressEvent ip:
                    IsOperationRunning = true;
                    OperationStatus = $"Instalando: {ip.InstanceName} - {ip.Stage}";
                    OperationProgress = ip.BytesTotal > 0 ? (double)ip.BytesCompleted / ip.BytesTotal * 100 : (ip.FilesTotal > 0 ? (double)ip.FilesCompleted / ip.FilesTotal * 100 : 0);
                    break;
                case UpdateProgressEvent up:
                    IsOperationRunning = true;
                    OperationStatus = $"Atualizando: {up.InstanceId} - {up.Stage}";
                    OperationProgress = up.BytesTotal > 0 ? (double)up.BytesCompleted / up.BytesTotal * 100 : (up.FilesTotal > 0 ? (double)up.FilesCompleted / up.FilesTotal * 100 : 0);
                    break;
                case RepairProgressEvent rp:
                    IsOperationRunning = true;
                    OperationStatus = $"Reparando: {rp.InstanceId} - {rp.Stage}";
                    OperationProgress = rp.BytesTotal > 0 ? (double)rp.BytesCompleted / rp.BytesTotal * 100 : (rp.FilesTotal > 0 ? (double)rp.FilesCompleted / rp.FilesTotal * 100 : 0);
                    break;
                case InstanceInstalledEvent ii:
                    IsOperationRunning = false;
                    OperationStatus = $"Instalado: {ii.InstanceName}";
                    OperationProgress = 100;
                    _ = ReloadInstancesAsync();
                    break;
                case InstanceUpdatedEvent iu:
                    IsOperationRunning = false;
                    OperationStatus = "Atualização concluída";
                    OperationProgress = 100;
                    _ = ReloadInstancesAsync();
                    break;
                case InstanceRepairedEvent ir:
                    IsOperationRunning = false;
                    OperationStatus = $"Reparado: {ir.RepairedFileCount} arquivos";
                    OperationProgress = 100;
                    _ = ReloadInstancesAsync();
                    break;
                case InstanceVerifiedEvent iv:
                    OperationStatus = iv.IsHealthy ? "Verificação: Tudo certo" : $"Verificação: {iv.ProblemCount} problemas";
                    OperationProgress = 100;
                    break;
                case LauncherErrorEvent le:
                    IsOperationRunning = false;
                    OperationStatus = $"Erro: {le.Message}";
                    OperationProgress = 0;
                    AddLog($"ERRO [{le.Code}]: {le.Message}");
                    break;
                case DownloadProgressEvent dp:
                    OperationStatus = $"Baixando: {dp.CurrentFile ?? "..."} ({dp.BytesCompleted}/{dp.BytesTotal})";
                    OperationProgress = dp.Fraction * 100;
                    break;
            }
        });
    }

    [RelayCommand]
    private async Task ReloadInstancesAsync()
    {
        try
        {
            AddLog("Recarregando lista de instâncias...");
            var manifests = await _core.ListInstancesAsync();
            var items = manifests.Select(m => new InstanceItem(m)).ToList();

            Instances.Clear();
            foreach (var item in items)
            {
                Instances.Add(item);
            }

            AddLog($"{Instances.Count} instância(s) carregada(s)");
        }
        catch (Exception ex)
        {
            AddLog($"Erro ao carregar instâncias: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task VerifyInstanceAsync(InstanceItem? item)
    {
        if (item == null)
        {
            return;
        }

        try
        {
            AddLog($"Verificando: {item.Name}");
            var report = await _core.VerifyAsync(item.Manifest.InstanceId);

            item.LastVerified = DateTimeOffset.Now;
            item.IsHealthy = report.IsHealthy;
            item.ProblemCount = report.Problems.Count;

            if (report.IsHealthy)
            {
                AddLog($"Verificação OK: {item.Name}");
            }
            else
            {
                AddLog($"Verificação com problemas: {item.Name} - {report.Problems.Count} problema(s)");
                foreach (var file in report.Broken)
                {
                    AddLog($"  - {file.Path}: {file.Verdict}");
                }
            }
        }
        catch (Exception ex)
        {
            AddLog($"Erro na verificação: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RepairInstanceAsync(InstanceItem? item)
    {
        if (item == null)
        {
            return;
        }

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
            AddLog($"Erro no reparo: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenInstanceFolder(InstanceItem? item)
    {
        if (item == null)
        {
            return;
        }

        var instancePath = Path.Combine(_paths.InstancesDirectory, item.Manifest.InstanceId);
        try
        {
            System.Diagnostics.Process.Start("xdg-open", instancePath);
        }
        catch (Exception ex)
        {
            AddLog($"Erro ao abrir pasta: {ex.Message}");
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
    private DateTimeOffset? _lastVerified;

    [ObservableProperty]
    private bool _isHealthy;

    [ObservableProperty]
    private int _problemCount;

    public string SizeFormatted => SizeBytes >= 1_000_000_000
        ? $"{SizeBytes / 1_000_000_000.0:F1} GB"
        : $"{SizeBytes / 1_000_000.0:F0} MB";
}
