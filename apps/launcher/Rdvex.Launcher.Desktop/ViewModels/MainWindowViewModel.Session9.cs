using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Sessão 9: busca global da topbar e cópia do IP dos cards de servidor.
/// </summary>
public partial class MainWindowViewModel
{
    private bool _session9Initialized;

    [ObservableProperty]
    private string _globalSearchText = string.Empty;

    public ObservableCollection<InstanceItem> VisibleInstances { get; } = new();

    partial void OnGlobalSearchTextChanged(string value) => ApplyGlobalSearch();

    /// <summary>Liga a busca global; chamado no fim do construtor, quando Instances já existe.</summary>
    private void InitializeSession9()
    {
        if (_session9Initialized)
        {
            return;
        }

        _session9Initialized = true;
        Instances.CollectionChanged += (_, _) => ApplyGlobalSearch();
        ApplyGlobalSearch();
    }

    private void ApplyGlobalSearch()
    {
        var query = GlobalSearchText?.Trim() ?? string.Empty;
        VisibleInstances.Clear();
        foreach (var item in Instances.Where(i =>
                     GlobalSearchFilter.Matches(i.Name, i.MinecraftVersion, i.Loader, query)))
        {
            VisibleInstances.Add(item);
        }

        // A topbar também filtra a lista de servidores.
        ServerFilterText = query;
    }

    [RelayCommand]
    private async Task CopyServerAddressAsync(ServerStatusViewModel? server)
    {
        if (server is null)
        {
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
    }
}
