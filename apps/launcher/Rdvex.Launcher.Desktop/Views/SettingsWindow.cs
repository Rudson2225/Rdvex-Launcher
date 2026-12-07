using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views;

/// <summary>
/// Modal de configurações: aplica RAM e Java na hora (os setters persistem) e
/// deixa o diretório de dados em rascunho até o OK. Cancelar restaura o snapshot.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly MainWindowViewModel _viewModel = null!;
    private readonly double _minRamGb = 1;
    private readonly double _maxRamGb = 4;
    private readonly JavaRuntimeItemViewModel? _selectedJavaRuntime;
    private readonly string _dataDirectory = string.Empty;

    /// <summary>Só para o loader/preview de XAML; a janela real usa o construtor com o ViewModel.</summary>
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(MainWindowViewModel viewModel)
        : this()
    {
        // Snapshot antes de qualquer binding: os sliders podem escrever no VM ao carregar.
        _viewModel = viewModel;
        _minRamGb = viewModel.MinRamGb;
        _maxRamGb = viewModel.MaxRamGb;
        _selectedJavaRuntime = viewModel.SelectedJavaRuntime;
        _dataDirectory = viewModel.DataDirectory;

        DataContext = viewModel;
        DataDirectoryBox.Text = _dataDirectory;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async void OnSelectJavaClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Selecionar executável Java",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Executável Java")
                    {
                        Patterns = ["java", "java.exe", "*"],
                    },
                ],
            });
        }
        catch (Exception ex)
        {
            _viewModel.ReportUiError($"Não foi possível abrir o seletor de arquivos: {ex.Message}");
            return;
        }

        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            _viewModel.ReportUiError("O arquivo selecionado não tem caminho local acessível.");
            return;
        }

        _viewModel.SelectJavaExecutable(path);
    }

    private async void OnChangeDataDirectoryClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Selecionar diretório de dados",
                AllowMultiple = false,
            });
        }
        catch (Exception ex)
        {
            _viewModel.ReportUiError($"Não foi possível abrir o seletor de pastas: {ex.Message}");
            return;
        }

        if (folders.Count == 0)
        {
            return;
        }

        var path = folders[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            _viewModel.ReportUiError("A pasta selecionada não tem caminho local acessível.");
            return;
        }

        // Rascunho: só vai para o VM no OK.
        DataDirectoryBox.Text = path;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.MinRamGb = _minRamGb;
        _viewModel.MaxRamGb = _maxRamGb;
        _viewModel.SelectedJavaRuntime = _selectedJavaRuntime;
        Close(false);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        var path = DataDirectoryBox.Text?.Trim() ?? string.Empty;
        if (!string.Equals(path, _dataDirectory, StringComparison.Ordinal))
        {
            _viewModel.SetDataDirectory(path);
        }

        Close(true);
    }
}
