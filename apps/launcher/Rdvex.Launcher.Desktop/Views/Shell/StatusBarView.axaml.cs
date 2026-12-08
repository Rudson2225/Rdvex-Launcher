using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views.Shell;

public partial class StatusBarView : UserControl
{
    public StatusBarView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
