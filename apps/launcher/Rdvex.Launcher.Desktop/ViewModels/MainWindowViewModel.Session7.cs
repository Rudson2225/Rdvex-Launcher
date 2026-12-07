using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rdvex.Launcher.Core.Abstractions.News;
using Rdvex.Launcher.Core.Abstractions.Servers;
using Rdvex.Launcher.Core.Application.Instances;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Sessão 7: shell Prism + painéis de notícias e servidores.
/// </summary>
public partial class MainWindowViewModel
{
    private readonly INewsService? _newsService;
    private readonly IServerDirectoryService? _serverDirectoryService;
    private readonly List<ServerStatusViewModel> _allServers = new();
    private const int ServersPageSize = 20;
    private const int NewsPreviewCount = 5;

    private readonly List<NewsItemViewModel> _allNews = new();
    public ObservableCollection<NewsItemViewModel> News { get; } = new();

    public ObservableCollection<ServerStatusViewModel> Servers { get; } = new();

    [ObservableProperty]
    private bool _isNewsLoading;

    [ObservableProperty]
    private string _newsError = string.Empty;

    [ObservableProperty]
    private bool _showAllNews;

    public bool HasNewsError => !string.IsNullOrWhiteSpace(NewsError);
    public bool HasMoreNews => !ShowAllNews && _allNews.Count > NewsPreviewCount;
    public bool HasNoNews => !IsNewsLoading && _allNews.Count == 0 && !HasNewsError;

    [ObservableProperty]
    private bool _isServersLoading;

    [ObservableProperty]
    private string _serversError = string.Empty;

    public bool HasServersError => !string.IsNullOrWhiteSpace(ServersError);
    public bool HasNoServers => !IsServersLoading && Servers.Count == 0 && !HasServersError;

    [ObservableProperty]
    private string _serverFilterText = string.Empty;

    [ObservableProperty]
    private string _serverVersionFilter = string.Empty;

    [ObservableProperty]
    private bool _onlineOnly;

    [ObservableProperty]
    private int _serversPage = 1;

    [ObservableProperty]
    private bool _hasNextServersPage;

    [ObservableProperty]
    private bool _hasPreviousServersPage;

    public string ServersPageText => $"Página {ServersPage}";

    public bool HasSelection => SelectedInstance is not null;

    public string SelectedInstanceName =>
        SelectedInstance?.Name ?? "Nenhuma instância selecionada";

    partial void OnSelectedInstanceChanged(InstanceItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedInstanceName));
        ConnectServerCommand.NotifyCanExecuteChanged();
    }

    partial void OnServerFilterTextChanged(string value) => ApplyServerFilters(resetPage: true);
    partial void OnServerVersionFilterChanged(string value) => ApplyServerFilters(resetPage: true);
    partial void OnOnlineOnlyChanged(bool value) => ApplyServerFilters(resetPage: true);
    partial void OnNewsErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasNewsError));
        OnPropertyChanged(nameof(HasNoNews));
    }
    partial void OnIsNewsLoadingChanged(bool value) => OnPropertyChanged(nameof(HasNoNews));
    partial void OnServersErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasServersError));
        OnPropertyChanged(nameof(HasNoServers));
    }
    partial void OnIsServersLoadingChanged(bool value) => OnPropertyChanged(nameof(HasNoServers));

    private void RebuildNews()
    {
        News.Clear();
        var source = ShowAllNews ? _allNews : _allNews.Take(NewsPreviewCount);
        foreach (var item in source)
        {
            News.Add(item);
        }
        OnPropertyChanged(nameof(HasMoreNews));
        OnPropertyChanged(nameof(HasNoNews));
    }

    [RelayCommand]
    private async Task RefreshNewsAsync() => await LoadNewsAsync(forceRefresh: true);

    [RelayCommand]
    private void ShowMoreNews()
    {
        ShowAllNews = true;
        RebuildNews();
    }

    [RelayCommand]
    private static void OpenNews(NewsItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        item.Open();
    }

    public async Task LoadNewsAsync(bool forceRefresh)
    {
        if (_newsService is null)
        {
            _allNews.Clear();
            RebuildNews();
            NewsError = "Serviço de notícias indisponível.";
            return;
        }

        IsNewsLoading = true;
        NewsError = string.Empty;
        try
        {
            var items = await _newsService.GetNewsAsync(forceRefresh, default);
            _allNews.Clear();
            _allNews.AddRange(items.Take(20).Select(i => new NewsItemViewModel(i)));

            if (_allNews.Count == 0)
            {
                NewsError = "Não foi possível carregar as notícias agora.";
            }
        }
        catch (Exception ex)
        {
            if (_allNews.Count == 0)
            {
                NewsError = $"Não foi possível carregar as notícias: {ex.Message}";
            }
        }
        finally
        {
            IsNewsLoading = false;
            ShowAllNews = false;
            RebuildNews();
        }
    }

    [RelayCommand]
    private async Task RefreshServersAsync() => await LoadServersAsync(forceRefresh: true);

    public async Task LoadServersAsync(bool forceRefresh)
    {
        if (_serverDirectoryService is null)
        {
            _allServers.Clear();
            ApplyServerFilters(resetPage: true);
            ServersError = "Serviço de servidores indisponível.";
            return;
        }

        IsServersLoading = true;
        ServersError = string.Empty;
        try
        {
            var items = await _serverDirectoryService.GetServersAsync(forceRefresh, default);
            _allServers.Clear();
            _allServers.AddRange(items.Select(s => new ServerStatusViewModel(s)));
            ApplyServerFilters(resetPage: true);
            if (_allServers.Count == 0)
            {
                ServersError = "Não foi possível carregar os servidores agora.";
            }
        }
        catch (Exception ex)
        {
            if (_allServers.Count == 0)
            {
                ServersError = $"Não foi possível carregar os servidores: {ex.Message}";
            }
            ApplyServerFilters(resetPage: false);
        }
        finally
        {
            IsServersLoading = false;
            OnPropertyChanged(nameof(HasNoServers));
        }
    }

    private void ApplyServerFilters(bool resetPage)
    {
        if (resetPage)
        {
            ServersPage = 1;
        }

        IEnumerable<ServerStatusViewModel> query = _allServers;
        var text = ServerFilterText?.Trim();
        if (!string.IsNullOrWhiteSpace(text))
        {
            query = query.Where(s =>
                s.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                s.HostPort.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                s.Motd.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        var version = ServerVersionFilter?.Trim();
        if (!string.IsNullOrWhiteSpace(version))
        {
            query = query.Where(s => s.Version.Contains(version, StringComparison.OrdinalIgnoreCase));
        }

        if (OnlineOnly)
        {
            query = query.Where(s => s.IsOnline);
        }

        var filtered = query.ToList();
        var totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)ServersPageSize));
        if (ServersPage > totalPages)
        {
            ServersPage = totalPages;
        }

        var pageItems = filtered
            .Skip((ServersPage - 1) * ServersPageSize)
            .Take(ServersPageSize)
            .ToList();

        Servers.Clear();
        foreach (var item in pageItems)
        {
            Servers.Add(item);
        }

        HasPreviousServersPage = ServersPage > 1;
        HasNextServersPage = ServersPage < totalPages;
        OnPropertyChanged(nameof(ServersPageText));
        OnPropertyChanged(nameof(HasNoServers));
        OnPropertyChanged(nameof(HasServersError));
    }

    [RelayCommand]
    private void NextServersPage()
    {
        if (!HasNextServersPage) return;
        ServersPage++;
        ApplyServerFilters(resetPage: false);
    }

    [RelayCommand]
    private void PreviousServersPage()
    {
        if (!HasPreviousServersPage) return;
        ServersPage--;
        ApplyServerFilters(resetPage: false);
    }

    [RelayCommand(CanExecute = nameof(CanConnectServer))]
    private async Task ConnectServerAsync(ServerStatusViewModel? server)
    {
        if (server is null)
        {
            return;
        }

        if (SelectedInstance is null)
        {
            OperationStatus = "Selecione uma instância para conectar.";
            SetError("Selecione uma instância para conectar.");
            return;
        }

        try
        {
            await CopyToClipboardAsync(server.HostPort);
            AddLog($"Endereço copiado: {server.HostPort}");
        }
        catch (Exception ex)
        {
            AddLog($"Não foi possível copiar o endereço: {ex.Message}");
        }

        var args = BuildQuickPlayArgs(SelectedInstance.MinecraftVersion, server.Address, server.Port);
        await LaunchInstanceWithArgsAsync(SelectedInstance, args, $"Conectando a {server.Name}...");
    }

    private bool CanConnectServer(ServerStatusViewModel? server) => server is not null && SelectedInstance is not null;

    internal static string BuildQuickPlayArgs(string? minecraftVersion, string host, int port)
    {
        if (SupportsQuickPlayMultiplayer(minecraftVersion))
        {
            return $"--quickPlayMultiplayer \"{host}:{port}\"";
        }

        return $"--server \"{host}\" --port {port.ToString(CultureInfo.InvariantCulture)}";
    }

    internal static bool SupportsQuickPlayMultiplayer(string? minecraftVersion)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion))
        {
            return false;
        }

        var parts = minecraftVersion.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var major)) return false;
        if (!int.TryParse(new string(parts[1].TakeWhile(char.IsDigit).ToArray()), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minor)) return false;
        return major > 1 || (major == 1 && minor >= 20);
    }

    private static async Task CopyToClipboardAsync(string text)
    {
        // TopLevel precisa vir da UI; o VM tenta achar a janela ativa via App.Current.
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = desktop.MainWindow ?? desktop.Windows.FirstOrDefault(w => w is not null);
            var clipboard = window?.Clipboard;
            if (clipboard is not null)
            {
                await ClipboardExtensions.SetTextAsync(clipboard, text);
                return;
            }
        }

        throw new InvalidOperationException("Clipboard indisponível.");
    }

    public async Task LoadSession7PanelsAsync()
    {
        await Task.WhenAll(LoadNewsAsync(forceRefresh: false), LoadServersAsync(forceRefresh: false));
    }

    private async Task LaunchInstanceWithArgsAsync(InstanceItem item, string additionalArguments, string status)
    {
        ClearError();
        try
        {
            IsLaunching = true;
            OperationStatus = status;
            OperationProgress = 0;
            IsOperationRunning = true;

            var launchContext = new InstanceLaunchContext
            {
                InstanceId = item.Manifest.InstanceId,
                InstanceName = item.Manifest.InstanceName,
                Manifest = item.Manifest,
                JavaPath = SelectedJavaRuntime?.ExecutablePath ?? _settings.JavaExecutableOverride,
                AdditionalArguments = additionalArguments,
                MinimumMemoryMb = MbFromGb(MinRamGb),
                MaximumMemoryMb = MbFromGb(MaxRamGb),
            };

            var launchResult = await _core.LaunchAsync(item.Manifest.InstanceId, launchContext, default);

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
}
