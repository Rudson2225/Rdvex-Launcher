using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.Launcher.Desktop.Views;

public partial class JavaWindow : Window
{
    /// <summary>Só para o loader/preview de XAML; a janela real usa o construtor com o ViewModel.</summary>
    public JavaWindow()
    {
        InitializeComponent();
    }

    public JavaWindow(MainWindowViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
