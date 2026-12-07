namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Sessão 7: estado derivado da instância selecionada para o shell Prism.
/// </summary>
public partial class MainWindowViewModel
{
    public bool HasSelection => SelectedInstance is not null;

    public string SelectedInstanceName =>
        SelectedInstance?.Name ?? "Nenhuma instância selecionada";

    partial void OnSelectedInstanceChanged(InstanceItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedInstanceName));
    }
}
