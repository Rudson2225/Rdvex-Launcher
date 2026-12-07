using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views.Tabs;

public partial class DownloadsTabView : UserControl
{
    public DownloadsTabView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
