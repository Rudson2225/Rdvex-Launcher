using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views.Shell;

public partial class DetailsPanel : UserControl
{
    public DetailsPanel()
    {
        InitializeComponent();
    }

    public event EventHandler? EditRequested;

    public event EventHandler? CopyRequested;

    public event EventHandler? DeleteRequested;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnEditClick(object? sender, RoutedEventArgs e) => EditRequested?.Invoke(this, EventArgs.Empty);

    private void OnCopyClick(object? sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);

    private void OnDeleteClick(object? sender, RoutedEventArgs e) => DeleteRequested?.Invoke(this, EventArgs.Empty);
}
