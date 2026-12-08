using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views;

/// <summary>
/// Modal de configurações: edita rascunhos e só aplica no OK. Cancelar descarta.
/// </summary>
public partial class SettingsWindow : Window, INotifyPropertyChanged
{
    private readonly MainWindowViewModel _viewModel = null!;
    private PropertyChangedEventHandler? _propertyChanged;
    private double _draftMinRamGb = 1;
    private double _draftMaxRamGb = 4;
    private JavaRuntimeItemViewModel? _draftSelectedJavaRuntime;
    private string? _draftDataDirectory = string.Empty;

    public ObservableCollection<JavaRuntimeItemViewModel> DraftJavaRuntimes { get; } = new();

    public string DraftMinRamLabel => $"Mín. {DraftMinRamGb:0} GB";

    public string DraftMaxRamLabel => $"Máx. {DraftMaxRamGb:0} GB";

    public double DraftMinRamGb
    {
        get => _draftMinRamGb;
        set
        {
            if (!SetProperty(ref _draftMinRamGb, Math.Clamp(value, 1, 16)))
            {
                return;
            }

            if (_draftMinRamGb > _draftMaxRamGb)
            {
                _draftMaxRamGb = _draftMinRamGb;
                OnPropertyChanged(nameof(DraftMaxRamGb));
                OnPropertyChanged(nameof(DraftMaxRamLabel));
            }

            OnPropertyChanged(nameof(DraftMinRamLabel));
        }
    }

    public double DraftMaxRamGb
    {
        get => _draftMaxRamGb;
        set
        {
            if (!SetProperty(ref _draftMaxRamGb, Math.Clamp(value, 1, 16)))
            {
                return;
            }

            if (_draftMaxRamGb < _draftMinRamGb)
            {
                _draftMinRamGb = _draftMaxRamGb;
                OnPropertyChanged(nameof(DraftMinRamGb));
                OnPropertyChanged(nameof(DraftMinRamLabel));
            }

            OnPropertyChanged(nameof(DraftMaxRamLabel));
        }
    }

    public JavaRuntimeItemViewModel? DraftSelectedJavaRuntime
    {
        get => _draftSelectedJavaRuntime;
        set => SetProperty(ref _draftSelectedJavaRuntime, value);
    }

    public string? DraftDataDirectory
    {
        get => _draftDataDirectory;
        set => SetProperty(ref _draftDataDirectory, value);
    }

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => _propertyChanged += value;
        remove => _propertyChanged -= value;
    }

    /// <summary>Só para o loader/preview de XAML; a janela real usa o construtor com o ViewModel.</summary>
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(MainWindowViewModel viewModel)
        : this()
    {
        _viewModel = viewModel;
        _draftMinRamGb = viewModel.MinRamGb;
        _draftMaxRamGb = viewModel.MaxRamGb;
        _draftSelectedJavaRuntime = viewModel.SelectedJavaRuntime;
        _draftDataDirectory = viewModel.DataDirectory;

        foreach (var runtime in viewModel.JavaRuntimes)
        {
            DraftJavaRuntimes.Add(runtime);
        }

        DataContext = viewModel;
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

        var runtime = new JavaRuntimeItemViewModel(path);
        if (!DraftJavaRuntimes.Any(existing =>
                string.Equals(existing.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            DraftJavaRuntimes.Add(runtime);
        }

        DraftSelectedJavaRuntime = runtime;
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
        DraftDataDirectory = path;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        var path = DraftDataDirectory?.Trim() ?? string.Empty;
        if (path.Length == 0 || !_viewModel.SetDataDirectory(path))
        {
            return;
        }

        _viewModel.MinRamGb = DraftMinRamGb;
        _viewModel.MaxRamGb = DraftMaxRamGb;
        _viewModel.SelectedJavaRuntime = DraftSelectedJavaRuntime;
        Close(true);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
