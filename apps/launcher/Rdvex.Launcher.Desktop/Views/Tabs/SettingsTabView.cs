using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views.Tabs;

public partial class SettingsTabView : UserControl
{
    public SettingsTabView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async void OnChangeDataDirectoryClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            viewModel.ReportUiError("Não foi possível acessar o seletor de pastas.");
            return;
        }

        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Selecionar diretório de dados",
                AllowMultiple = false,
            });
        }
        catch (Exception ex)
        {
            viewModel.ReportUiError($"Não foi possível abrir o seletor de pastas: {ex.Message}");
            return;
        }

        if (folders.Count == 0)
        {
            return;
        }

        var path = folders[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            viewModel.ReportUiError("A pasta selecionada não tem caminho local acessível.");
            return;
        }

        if (!viewModel.SetDataDirectory(path))
        {
            return;
        }
    }
}
