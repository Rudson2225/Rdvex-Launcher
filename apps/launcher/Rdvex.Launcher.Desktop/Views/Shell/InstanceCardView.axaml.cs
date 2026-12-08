using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views.Shell;

public partial class InstanceCardView : UserControl
{
    public InstanceCardView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
