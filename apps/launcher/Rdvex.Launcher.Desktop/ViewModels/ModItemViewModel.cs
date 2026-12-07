using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Rdvex.Launcher.Core.Abstractions.Instances;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Linha da lista de mods do modal de edicao. Ligar/desligar persiste pelo
/// callback injetado; uma falha reverte a caixa e vira <see cref="ErrorMessage"/>.
/// </summary>
public sealed partial class ModItemViewModel : ObservableObject
{
    private readonly Func<ModItemViewModel, bool, Task<bool>>? _toggleAsync;
    private bool _suppressToggle;
    private int _toggleRequest;

    public ModItemViewModel(
        InstanceMod mod,
        Func<ModItemViewModel, bool, Task<bool>>? toggleAsync = null)
    {
        ArgumentNullException.ThrowIfNull(mod);

        Name = mod.Name;
        Version = string.IsNullOrWhiteSpace(mod.Version) ? "—" : mod.Version;
        FileName = mod.FileName;
        IsManaged = mod.IsManaged;
        ManagedToolTip = mod.IsManaged
            ? "Mod do modpack: verify/repair restaura o arquivo, então ele não pode ser desabilitado ou removido aqui."
            : string.Empty;
        _toggleAsync = toggleAsync;
        _enabled = mod.Enabled;
    }

    public string Name { get; }

    /// <summary>Versao declarada; "—" quando o JAR nao informa.</summary>
    public string Version { get; }

    public string VersionDisplay => Version;

    /// <summary>Nome real no disco, usado pelo servico de mods.</summary>
    public string FileName { get; }

    /// <summary>Mod do modpack: verify/repair restaura, entao nao pode ser alterado aqui.</summary>
    public bool IsManaged { get; }

    public string ManagedToolTip { get; }

    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public bool HasError => ErrorMessage.Length > 0;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnEnabledChanged(bool value)
    {
        if (_suppressToggle)
        {
            return;
        }

        var callback = _toggleAsync;
        if (callback is null)
        {
            Revert(value, "Alteração de mods indisponível.");
            return;
        }

        // Fire-and-forget de proposito: a UI nao espera o disco. O metodo
        // trata toda excecao e so mexe em propriedades no contexto de volta.
        _ = ApplyToggleAsync(callback, value, ++_toggleRequest);
    }

    /// <summary>Mensagem real do servico, exibida junto da linha.</summary>
    public void ReportError(string message) => ErrorMessage = message;

    private async Task ApplyToggleAsync(
        Func<ModItemViewModel, bool, Task<bool>> callback,
        bool requested,
        int request)
    {
        bool succeeded;
        try
        {
            succeeded = await callback(this, requested);
        }
        catch (Exception exception)
        {
            succeeded = false;
            if (request == _toggleRequest)
            {
                ErrorMessage = exception.Message;
            }
        }

        if (request != _toggleRequest)
        {
            return;
        }

        if (succeeded)
        {
            ErrorMessage = string.Empty;
            return;
        }

        if (ErrorMessage.Length == 0)
        {
            ErrorMessage = "Não foi possível alterar o mod.";
        }

        Revert(requested, ErrorMessage);
    }

    private void Revert(bool requested, string error)
    {
        _suppressToggle = true;
        Enabled = !requested;
        _suppressToggle = false;
        ErrorMessage = error;
    }
}
