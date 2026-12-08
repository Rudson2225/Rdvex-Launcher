using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views;

/// <summary>
/// Modal "Nova Instância": alterna entre catálogo Modrinth, manifest por URL e
/// importação de arquivo, reaproveitando os comandos do MainWindowViewModel.
/// </summary>
public partial class NewInstanceWindow : Window
{
    private readonly ListBox _sourceList;
    private readonly Control _modrinthPanel;
    private readonly Control _customPanel;
    private readonly Control _importPanel;
    private readonly Control _curseForgePanel;
    private readonly Button _okButton;

    public NewInstanceWindow()
    {
        InitializeComponent();

        _sourceList = Require<ListBox>("SourceList");
        _modrinthPanel = Require<Control>("ModrinthPanel");
        _customPanel = Require<Control>("CustomPanel");
        _importPanel = Require<Control>("ImportPanel");
        _curseForgePanel = Require<Control>("CurseForgePanel");
        _okButton = Require<Button>("OkButton");
    }

    public NewInstanceWindow(MainWindowViewModel vm)
        : this()
    {
        DataContext = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        Closed += OnClosed;

        // Default do modal: Modrinth (índice 2 na lista de origens).
        _sourceList.SelectedIndex = 2;
    }

    private T Require<T>(string name) where T : Control
    {
        return this.FindControl<T>(name)
            ?? throw new InvalidOperationException($"Controle '{name}' ausente em NewInstanceWindow.axaml.");
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedVersion)
            or nameof(MainWindowViewModel.ManifestUrl)
            or nameof(MainWindowViewModel.IsInstalling))
        {
            UpdateOkState();
        }
    }

    private void OnSourceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_sourceList.SelectedItem is not ListBoxItem item)
        {
            return;
        }

        var source = item.Tag as string ?? string.Empty;
        _modrinthPanel.IsVisible = source == "modrinth";
        _customPanel.IsVisible = source == "custom";
        _importPanel.IsVisible = source == "import";
        _curseForgePanel.IsVisible = source == "curseforge";
        UpdateOkState();
    }

    private string ActiveSource =>
        _sourceList.SelectedItem is ListBoxItem item
            ? item.Tag as string ?? string.Empty
            : string.Empty;

    private void UpdateOkState()
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            _okButton.IsEnabled = false;
            return;
        }

        _okButton.IsEnabled = !vm.IsInstalling && ActiveSource switch
        {
            "modrinth" => vm.SelectedVersion is not null,
            "custom" => !string.IsNullOrWhiteSpace(vm.ManifestUrl),
            "import" => true,
            _ => false,
        };
    }

    private async void OnCatalogSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || vm.SelectedCatalogItem is not { } item
            || !vm.LoadVersionsCommand.CanExecute(item))
        {
            return;
        }

        await vm.LoadVersionsCommand.ExecuteAsync(item);
    }

    private async void OnImportMrpackClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            await PickAndImportAsync(vm);
        }
    }

    private async Task PickAndImportAsync(MainWindowViewModel vm)
    {
        if (vm.IsInstalling)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Importar modpack",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Modpacks (.mrpack, .json)")
                    {
                        Patterns = ["*.mrpack", "*.json"],
                    },
                ],
            });
        }
        catch (Exception ex)
        {
            vm.ReportUiError($"Não foi possível abrir o seletor de arquivos: {ex.Message}");
            return;
        }

        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            vm.ReportUiError("O arquivo selecionado não tem caminho local acessível.");
            return;
        }

        await vm.ImportMrpackAsync(path);
    }

    private async void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        switch (ActiveSource)
        {
            case "modrinth":
                if (vm.SelectedVersion is { } version
                    && vm.InstallFromCatalogCommand.CanExecute(version))
                {
                    await vm.InstallFromCatalogCommand.ExecuteAsync(version);
                }
                break;

            case "custom":
                if (!string.IsNullOrWhiteSpace(vm.ManifestUrl)
                    && vm.AddManifestFromUrlCommand.CanExecute(null))
                {
                    await vm.AddManifestFromUrlCommand.ExecuteAsync(null);
                }
                break;

            case "import":
                await PickAndImportAsync(vm);
                break;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
