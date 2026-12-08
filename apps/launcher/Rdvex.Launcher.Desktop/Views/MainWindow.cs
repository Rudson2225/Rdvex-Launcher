using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Desktop.ViewModels;
using Rdvex.Launcher.Desktop.Views.Shell;

namespace Rdvex.Launcher.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly SidebarView _sidebar;
    private readonly ScrollViewer _contentScroll;
    private readonly StackPanel _serversSection;
    private readonly StackPanel _instancesSection;
    private readonly ListBox _instancesList;

    private bool _syncingNav;
    private int _lastSectionIndex;

    public MainWindow()
    {
        InitializeComponent();

        _sidebar = Require<SidebarView>("Sidebar");
        _contentScroll = Require<ScrollViewer>("ContentScroll");
        _serversSection = Require<StackPanel>("ServersSection");
        _instancesSection = Require<StackPanel>("InstancesSection");
        _instancesList = Require<ListBox>("InstancesList");

        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private T Require<T>(string name) where T : Control =>
        this.FindControl<T>(name)
        ?? throw new InvalidOperationException($"Controle '{name}' ausente em MainWindow.axaml.");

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

    private async void OnNavSelected(object? sender, int index)
    {
        if (_syncingNav || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        switch (index)
        {
            case 0:
                _lastSectionIndex = 0;
                _contentScroll.Offset = new Vector(0, 0);
                break;

            case 1:
                _lastSectionIndex = 1;
                _instancesSection.BringIntoView();
                break;

            case 3:
                _lastSectionIndex = 3;
                _serversSection.BringIntoView();
                break;

            case 2:
                await ShowNewInstanceAsync(viewModel);
                RestoreSectionSelection();
                break;

            case 4:
                await new DownloadsWindow(viewModel).ShowDialog(this);
                RestoreSectionSelection();
                break;

            case 5:
                await new JavaWindow(viewModel).ShowDialog(this);
                RestoreSectionSelection();
                break;

            case 6:
                await new SettingsWindow(viewModel).ShowDialog<bool>(this);
                RestoreSectionSelection();
                break;
        }
    }

    private async void OnNewInstanceRequested(object? sender, EventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        await ShowNewInstanceAsync(viewModel);
        RestoreSectionSelection();
    }

    private async void OnNewInstanceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        await ShowNewInstanceAsync(viewModel);
        RestoreSectionSelection();
    }

    private async Task ShowNewInstanceAsync(MainWindowViewModel viewModel)
    {
        var dialog = new NewInstanceWindow(viewModel);
        await dialog.ShowDialog(this);
    }

    private void RestoreSectionSelection()
    {
        _syncingNav = true;
        try
        {
            _sidebar.Select(_lastSectionIndex);
        }
        finally
        {
            _syncingNav = false;
        }
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel || IsTextInputFocused())
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F5:
                e.Handled = true;
                if (viewModel.ReloadInstancesCommand.CanExecute(null))
                {
                    await viewModel.ReloadInstancesCommand.ExecuteAsync(null);
                }

                if (viewModel.RefreshServersCommand.CanExecute(null))
                {
                    await viewModel.RefreshServersCommand.ExecuteAsync(null);
                }

                if (viewModel.RefreshNewsCommand.CanExecute(null))
                {
                    await viewModel.RefreshNewsCommand.ExecuteAsync(null);
                }
                break;

            case Key.N when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                e.Handled = true;
                await ShowNewInstanceAsync(viewModel);
                RestoreSectionSelection();
                break;

            case Key.Delete when viewModel.SelectedInstance is not null:
                e.Handled = true;
                OnDeleteClick(this, EventArgs.Empty);
                break;

            case Key.Escape:
                e.Handled = true;
                viewModel.SelectedInstance = null;
                FocusManager?.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
                break;

            case Key.Enter when _instancesList.IsKeyboardFocusWithin
                                && viewModel.SelectedInstance is { } selected
                                && viewModel.LaunchInstanceCommand.CanExecute(selected):
                e.Handled = true;
                await viewModel.LaunchInstanceCommand.ExecuteAsync(selected);
                break;
        }
    }

    private bool IsTextInputFocused()
    {
        var focused = FocusManager?.GetFocusedElement();
        return focused is TextBox
            || (focused is Visual visual && visual.FindAncestorOfType<TextBox>(true) is not null);
    }

    private async void OnEditClick(object? sender, EventArgs e)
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

    private async void OnCopyClick(object? sender, EventArgs e)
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

    private async void OnDeleteClick(object? sender, EventArgs e)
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
}
