using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views;

public partial class EditInstanceWindow : Window
{
    public EditInstanceWindow()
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
        if (DataContext is not EditInstanceViewModel viewModel)
        {
            return;
        }

        viewModel.ModFilePicker = PickModFileAsync;
        viewModel.JavaFilePicker = PickJavaFileAsync;
        viewModel.RequestClose += OnRequestClose;
        await viewModel.LoadAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is EditInstanceViewModel viewModel)
        {
            viewModel.RequestClose -= OnRequestClose;
        }
    }

    private void OnRequestClose(bool result) => Close(result);

    private async Task<string?> PickModFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Adicionar mod",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Mods (.jar)")
                {
                    Patterns = ["*.jar"],
                },
            ],
        });

        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    private async Task<string?> PickJavaFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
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

        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }
}
