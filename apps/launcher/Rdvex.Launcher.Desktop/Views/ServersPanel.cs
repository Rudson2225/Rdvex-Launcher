using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views;

public partial class ServersPanel : UserControl
{
    public ServersPanel()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
