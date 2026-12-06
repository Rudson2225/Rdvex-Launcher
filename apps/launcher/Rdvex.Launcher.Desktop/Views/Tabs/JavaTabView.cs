using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views.Tabs;

public partial class JavaTabView : UserControl
{
    public JavaTabView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async void OnSelectJavaClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            viewModel.ReportUiError("Não foi possível acessar o seletor de arquivos.");
            return;
        }

        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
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

        // O ViewModel valida nome, existência e reporta o erro no banner.
        viewModel.SelectJavaExecutable(path);
    }
}
