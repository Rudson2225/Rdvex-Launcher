using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views;

/// <summary>Modal genérico de confirmação; devolve true só no botão destrutivo.</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow()
        : this("Confirmar", string.Empty)
    {
    }

    public ConfirmWindow(string heading, string message)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        MessageText.Text = message;
        Opened += OnOpened;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnOpened(object? sender, EventArgs e) => CancelButton.Focus();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
}
