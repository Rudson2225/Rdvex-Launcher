using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Api;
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

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var dialog = new SettingsWindow(viewModel);
        await dialog.ShowDialog<bool>(this);
    }

    private async void OnDownloadsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var dialog = new DownloadsWindow(viewModel);
        await dialog.ShowDialog(this);
    }

    private async void OnJavaClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var dialog = new JavaWindow(viewModel);
        await dialog.ShowDialog(this);
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel
            || viewModel.SelectedInstance is not { } instance
            || viewModel.IsOperationRunning)
        {
            return;
        }

        if (App.ServiceProvider is not { } services)
        {
            viewModel.ReportUiError("Serviços do launcher indisponíveis para editar a instância.");
            return;
        }

        try
        {
            var settingsStore = services.GetRequiredService<IInstanceSettingsStore>();
            var modsService = services.GetRequiredService<IInstanceModsService>();
            var core = services.GetRequiredService<LauncherCore>();
            var globalSettings = services.GetRequiredService<ILauncherSettingsStore>().Load();
            var runtimes = (await core.ListJavaRuntimesAsync(CancellationToken.None))
                .Select(runtime => new JavaRuntimeItemViewModel(runtime))
                .ToList();

            var dialog = new EditInstanceWindow
            {
                DataContext = new EditInstanceViewModel(
                    instance,
                    settingsStore,
                    modsService,
                    core,
                    runtimes,
                    globalSettings),
            };

            if (await dialog.ShowDialog<bool>(this))
            {
                var instanceId = instance.Manifest.InstanceId;
                await viewModel.ReloadInstancesAsync();
                viewModel.SelectedInstance = viewModel.Instances
                    .FirstOrDefault(candidate => candidate.Manifest.InstanceId == instanceId);
                viewModel.StatusMessage = "Instância atualizada.";
            }
        }
        catch (Exception ex)
        {
            viewModel.ReportUiError($"Não foi possível editar a instância: {ex.Message}");
        }
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel
            || viewModel.SelectedInstance is not { } instance
            || viewModel.IsOperationRunning)
        {
            return;
        }

        if (App.ServiceProvider is not { } services)
        {
            viewModel.ReportUiError("Serviços do launcher indisponíveis para duplicar a instância.");
            return;
        }

        viewModel.IsOperationRunning = true;
        try
        {
            var core = services.GetRequiredService<LauncherCore>();
            var copy = await core.DuplicateInstanceAsync(
                instance.Manifest.InstanceId,
                newName: null,
                CancellationToken.None);

            await viewModel.ReloadInstancesAsync();
            viewModel.SelectedInstance = viewModel.Instances
                .FirstOrDefault(candidate => candidate.Manifest.InstanceId == copy.InstanceId);
            viewModel.StatusMessage = $"Instância duplicada: {copy.InstanceName}.";
        }
        catch (Exception ex)
        {
            viewModel.ReportUiError($"Não foi possível duplicar a instância: {ex.Message}");
        }
        finally
        {
            viewModel.IsOperationRunning = false;
        }
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel
            || viewModel.SelectedInstance is not { } instance
            || viewModel.IsOperationRunning)
        {
            return;
        }

        if (instance.IsRunning)
        {
            viewModel.ReportUiError("Pare a instância antes de excluir.");
            return;
        }

        if (App.ServiceProvider is not { } services)
        {
            viewModel.ReportUiError("Serviços do launcher indisponíveis para excluir a instância.");
            return;
        }

        try
        {
            var confirm = new ConfirmWindow(
                "Excluir instância",
                $"Excluir '{instance.Name}'? Esta ação não pode ser desfeita.");
            if (!await confirm.ShowDialog<bool>(this))
            {
                return;
            }

            viewModel.IsOperationRunning = true;
            try
            {
                var core = services.GetRequiredService<LauncherCore>();
                await core.DeleteInstanceAsync(instance.Manifest.InstanceId, CancellationToken.None);
                await viewModel.ReloadInstancesAsync();
                viewModel.SelectedInstance = null;
                viewModel.StatusMessage = $"Instância excluída: {instance.Name}.";
            }
            finally
            {
                viewModel.IsOperationRunning = false;
            }
        }
        catch (Exception ex)
        {
            viewModel.ReportUiError($"Não foi possível excluir a instância: {ex.Message}");
        }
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
