using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views.Tabs;

public partial class InstancesTabView : UserControl
{
    public InstancesTabView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async void OnImportMrpackClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel || viewModel.IsInstalling)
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

/// <summary>
/// Converte uma contagem em bool. Com <c>ConverterParameter=invert</c> inverte o
/// resultado, permitindo ligar o empty state à mesma fonte do ItemsControl.
/// </summary>
public class CountToBoolConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasItems = value is int count && count > 0;
        var invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
        return invert ? !hasItems : hasItems;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
