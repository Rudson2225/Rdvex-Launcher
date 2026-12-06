using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Rdvex.Launcher.Desktop.Views.Tabs;

public partial class JavaTabView : UserControl
{
    public JavaTabView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
