using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views.Shell;

public partial class SidebarView : UserControl
{
    private readonly ListBox _navList;

    public SidebarView()
    {
        InitializeComponent();
        _navList = this.FindControl<ListBox>("NavList")
            ?? throw new InvalidOperationException("Controle 'NavList' ausente em SidebarView.axaml.");
        Loaded += OnLoaded;
    }

    public event EventHandler<int>? NavSelected;

    public void Select(int index)
    {
        if (index < 0 || index >= _navList.ItemCount)
        {
            return;
        }

        _navList.SelectedIndex = index;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_navList.SelectedIndex < 0)
        {
            _navList.SelectedIndex = 0;
        }
    }

    private void OnNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_navList.SelectedIndex >= 0)
        {
            NavSelected?.Invoke(this, _navList.SelectedIndex);
        }
    }
}
