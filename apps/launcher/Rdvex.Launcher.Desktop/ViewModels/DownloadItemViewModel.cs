using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>Download/instalacao em andamento. Um item por operacao ativa.</summary>
public partial class DownloadItemViewModel : ObservableObject
{
    private readonly RelayCommand _cancelCommand;
    private string _detail;

    public DownloadItemViewModel(string name, string detail, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        Name = name;
        _detail = detail;
        _cancelCommand = new RelayCommand(cancel, () => IsActive);
    }

    public string Name { get; }

    public string Detail
    {
        get => _detail;
        set => SetProperty(ref _detail, value);
    }

    public string ProgressText => $"{Math.Clamp((int)Math.Round(ProgressPercent), 0, 100)}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private double _progressPercent;

    [ObservableProperty]
    private string _speedText = string.Empty;

    [ObservableProperty]
    private string _etaText = string.Empty;

    [ObservableProperty]
    private string _statusText = "Iniciando...";

    [ObservableProperty]
    private bool _isActive = true;

    public IRelayCommand CancelCommand => _cancelCommand;

    public void SetProgress(double percent) => ProgressPercent = Math.Clamp(percent, 0d, 100d);

    public void MarkFinished(string status)
    {
        StatusText = status;
        IsActive = false;
        _cancelCommand.NotifyCanExecuteChanged();
    }
}
