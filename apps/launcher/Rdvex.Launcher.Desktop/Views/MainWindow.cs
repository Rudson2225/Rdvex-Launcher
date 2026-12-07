using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.InitializeAsync();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    // Stubs da sessão 7: a próxima rodada liga estes botões aos fluxos reais.
    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
    }

    private void OnEditClick(object? sender, RoutedEventArgs e)
    {
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
    }

    private async void OnImportMrpackClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel || viewModel.IsInstalling)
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
            viewModel.ReportUiError($"Não foi possível abrir o seletor de arquivos: {ex.Message}");
            return;
        }

        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            viewModel.ReportUiError("O arquivo selecionado não tem caminho local acessível.");
            return;
        }

        await viewModel.ImportMrpackAsync(path);
    }
}
