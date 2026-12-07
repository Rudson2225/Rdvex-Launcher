using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Api;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>
/// Modal "Editar instancia": nome, memoria, Java, argumentos da JVM e mods.
///
/// <para>
/// Minecraft, loader e versao do loader sao somente leitura: trocar qualquer um
/// exige reinstalar o modpack, entao o modal nao oferece essa acao.
/// Picker de arquivos fica no code-behind; aqui so entram caminhos ja escolhidos.
/// </para>
/// </summary>
public partial class EditInstanceViewModel : ObservableObject
{
    public const int MinimumRamMb = 512;
    public const int MaximumRamMb = 8192;
    public const int MinimumMaxRamMb = 1024;
    public const int MaximumMaxRamMb = 16384;
    internal static (int Min, int Max) ClampBounds(int min, int max)
    {
        const int minFloor = MinimumRamMb;
        const int maxCeiling = MaximumMaxRamMb;

        min = Math.Max(minFloor, Math.Min(min, maxCeiling));
        max = Math.Max(minFloor, Math.Min(max, maxCeiling));

        if (min > max)
        {
            (min, max) = (max, min);
        }

        return (min, max);
    }
    public const int MaxNameLength = 120;

    private readonly InstanceItem _instance;
    private readonly IInstanceSettingsStore _settingsStore;
    private readonly IInstanceModsService _modsService;
    private readonly LauncherCore _core;
    private readonly LauncherSettings _globalSettings;
    private readonly string _instanceId;
    private int _busyDepth;

    public EditInstanceViewModel(
        InstanceItem instance,
        IInstanceSettingsStore settingsStore,
        IInstanceModsService modsService,
        LauncherCore core,
        IReadOnlyList<JavaRuntimeItemViewModel> javaRuntimes,
        LauncherSettings globalSettings)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(modsService);
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(javaRuntimes);
        ArgumentNullException.ThrowIfNull(globalSettings);

        _instance = instance;
        _settingsStore = settingsStore;
        _modsService = modsService;
        _core = core;
        _globalSettings = globalSettings;
        _instanceId = instance.Manifest.InstanceId;

        Name = instance.Name;
        MinecraftVersion = instance.MinecraftVersion;
        Loader = instance.Loader;
        LoaderVersion = string.IsNullOrWhiteSpace(instance.Manifest.LoaderVersion)
            ? "—"
            : instance.Manifest.LoaderVersion;
        MinecraftVersionOptions = [MinecraftVersion];
        LoaderOptions = [Loader];
        LoaderVersionOptions = [LoaderVersion];

        JavaRuntimes = new ObservableCollection<JavaRuntimeItemViewModel>(javaRuntimes);
        _minRamMb = Math.Clamp(globalSettings.MinMemoryMb, MinimumRamMb, MaximumRamMb);
        _maxRamMb = Math.Clamp(globalSettings.MaxMemoryMb, MinimumMaxRamMb, MaximumMaxRamMb);
        if (_maxRamMb < _minRamMb)
        {
            _maxRamMb = _minRamMb;
        }
    }

    /// <summary>Cancelar dispara <c>false</c>; salvar com sucesso dispara <c>true</c>.</summary>
    public event Action<bool>? RequestClose;

    /// <summary>Picker injetado pelo code-behind (a View conhece o TopLevel).</summary>
    public Func<Task<string?>>? ModFilePicker { get; set; }

    /// <summary>Picker injetado pelo code-behind (a View conhece o TopLevel).</summary>
    public Func<Task<string?>>? JavaFilePicker { get; set; }

    public string MinecraftVersion { get; }

    public string Loader { get; }

    public string LoaderVersion { get; }

    public string[] MinecraftVersionOptions { get; }

    public string[] LoaderOptions { get; }

    public string[] LoaderVersionOptions { get; }

    public string VersionNote { get; } =
        "Minecraft, loader e versão do loader exigem reinstalar a instância para alterar.";

    public ObservableCollection<JavaRuntimeItemViewModel> JavaRuntimes { get; }

    public ObservableCollection<ModItemViewModel> Mods { get; } = new();

    public bool HasNoMods => Mods.Count == 0;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinRamLabel))]
    private int _minRamMb = MinimumRamMb;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxRamLabel))]
    private int _maxRamMb = MinimumMaxRamMb;

    [ObservableProperty]
    private string _jvmArgs = string.Empty;

    [ObservableProperty]
    private JavaRuntimeItemViewModel? _selectedJavaRuntime;

    [ObservableProperty]
    private ModItemViewModel? _selectedMod;

    [ObservableProperty]
    private string _newModUrl = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private bool _isBusy;

    public string MinRamLabel => $"Mín. {MinRamMb} MB";

    public string MaxRamLabel => $"Máx. {MaxRamMb} MB";

    /// <summary>Carrega preferencias da instancia; campo nulo herda a global.</summary>
    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        BeginBusy();
        HasError = false;
        StatusMessage = "Carregando...";
        try
        {
            var settings = await _settingsStore.LoadAsync(_instanceId);

            MinRamMb = settings.MinMemoryMb ?? _globalSettings.MinMemoryMb;
            MaxRamMb = settings.MaxMemoryMb ?? _globalSettings.MaxMemoryMb;
            JvmArgs = settings.AdditionalJvmArguments ?? string.Empty;
            SelectedJavaRuntime = FindOrAddJava(
                settings.JavaExecutablePath ?? _globalSettings.JavaExecutableOverride);

            await ReloadModsCoreAsync();
            StatusMessage = string.Empty;
        }
        catch (Exception exception)
        {
            SetError($"Não foi possível carregar a instância: {exception.Message}");
        }
        finally
        {
            EndBusy();
        }
    }

    /// <summary>Valida, renomeia e grava as preferencias. Erros viram status, nunca excecao.</summary>
    public async Task<bool> SaveAsync()
    {
        if (IsBusy)
        {
            return false;
        }

        var name = Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            SetError("Informe um nome para a instância.");
            return false;
        }

        if (name.Length > MaxNameLength)
        {
            SetError($"O nome deve ter no máximo {MaxNameLength} caracteres.");
            return false;
        }

        if (MaxRamMb < MinRamMb)
        {
            SetError("A memória máxima deve ser maior ou igual à mínima.");
            return false;
        }

        BeginBusy();
        HasError = false;
        StatusMessage = "Salvando...";
        try
        {
            if (!string.Equals(name, _instance.Name, StringComparison.Ordinal))
            {
                await _core.RenameInstanceAsync(_instanceId, name);
                _instance.Name = name;
            }

            Name = name;
            await _settingsStore.SaveAsync(_instanceId, new InstanceSettings
            {
                MinMemoryMb = MinRamMb,
                MaxMemoryMb = MaxRamMb,
                JavaExecutablePath = SelectedJavaRuntime?.ExecutablePath,
                AdditionalJvmArguments = string.IsNullOrWhiteSpace(JvmArgs) ? null : JvmArgs.Trim(),
            });

            SetStatus("Alterações salvas.");
            return true;
        }
        catch (Exception exception)
        {
            SetError($"Não foi possível salvar: {exception.Message}");
            return false;
        }
        finally
        {
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task AddModFromFile(string? path)
    {
        if (IsBusy)
        {
            return;
        }

        var file = path;
        if (string.IsNullOrWhiteSpace(file))
        {
            var picker = ModFilePicker;
            if (picker is null)
            {
                SetError("Seletor de arquivos indisponível.");
                return;
            }

            try
            {
                file = await picker();
            }
            catch (Exception exception)
            {
                SetError($"Não foi possível abrir o seletor de arquivos: {exception.Message}");
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(file))
        {
            return;
        }

        await RunModOperationAsync(
            () => _modsService.AddFromFileAsync(_instanceId, file),
            "Mod adicionado.",
            "Não foi possível adicionar o mod");
    }

    [RelayCommand]
    private async Task AddModFromUrl()
    {
        if (IsBusy)
        {
            return;
        }

        var url = NewModUrl.Trim();
        if (url.Length == 0)
        {
            SetError("Informe a URL do mod.");
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            SetError("Informe uma URL http ou https válida.");
            return;
        }

        var added = await RunModOperationAsync(
            () => _modsService.AddFromUrlAsync(_instanceId, url),
            "Mod adicionado.",
            "Não foi possível adicionar o mod");

        if (added)
        {
            NewModUrl = string.Empty;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveMod))]
    private async Task RemoveMod(ModItemViewModel? mod)
    {
        if (IsBusy)
        {
            return;
        }

        var target = mod ?? SelectedMod;
        if (target is null)
        {
            SetError("Selecione um mod para remover.");
            return;
        }

        if (target.IsManaged)
        {
            SetError($"'{target.Name}' é gerenciado pelo modpack e não pode ser removido.");
            return;
        }

        await RunModOperationAsync(
            () => _modsService.RemoveAsync(_instanceId, target.FileName),
            $"Mod '{target.Name}' removido.",
            $"Não foi possível remover '{target.Name}'");
    }

    /// <summary>Recebe o caminho do picker ou abre o picker injetado pelo code-behind.</summary>
    [RelayCommand]
    private async Task SelectJava(string? path)
    {
        if (IsBusy)
        {
            return;
        }

        var executable = path;
        if (string.IsNullOrWhiteSpace(executable))
        {
            var picker = JavaFilePicker;
            if (picker is null)
            {
                SetError("Seletor de arquivos indisponível.");
                return;
            }

            try
            {
                executable = await picker();
            }
            catch (Exception exception)
            {
                SetError($"Não foi possível abrir o seletor de arquivos: {exception.Message}");
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(executable))
        {
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(executable.Trim());
        }
        catch (Exception exception)
        {
            SetError($"Caminho de Java inválido: {exception.Message}");
            return;
        }

        if (!File.Exists(fullPath))
        {
            SetError($"Executável Java não encontrado: {fullPath}");
            return;
        }

        SelectedJavaRuntime = FindOrAddJava(fullPath);
        SetStatus($"Java selecionado: {SelectedJavaRuntime?.DisplayText}");
    }

    [RelayCommand]
    private async Task Save()
    {
        if (await SaveAsync())
        {
            RequestClose?.Invoke(true);
        }
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);

    [RelayCommand]
    private async Task RefreshMods()
    {
        if (IsBusy)
        {
            return;
        }

        BeginBusy();
        HasError = false;
        StatusMessage = "Atualizando mods...";
        try
        {
            await ReloadModsCoreAsync();
            SetStatus(Mods.Count == 0
                ? "Nenhum mod encontrado."
                : $"{Mods.Count} mod(s) encontrado(s).");
        }
        catch (Exception exception)
        {
            SetError($"Não foi possível carregar os mods: {exception.Message}");
        }
        finally
        {
            EndBusy();
        }
    }

    partial void OnIsBusyChanged(bool value) =>
        RemoveModCommand.NotifyCanExecuteChanged();

    partial void OnSelectedModChanged(ModItemViewModel? value) =>
        RemoveModCommand.NotifyCanExecuteChanged();

    private bool CanRemoveMod(ModItemViewModel? mod) =>
        !IsBusy && (mod ?? SelectedMod) is { IsManaged: false };

    partial void OnMinRamMbChanged(int value)
    {
        var clamped = Math.Clamp(value, MinimumRamMb, MaximumRamMb);
        if (clamped != value)
        {
            MinRamMb = clamped;
            return;
        }

        if (MaxRamMb < clamped)
        {
            MaxRamMb = clamped;
        }
    }

    partial void OnMaxRamMbChanged(int value)
    {
        var clamped = Math.Clamp(value, MinimumMaxRamMb, MaximumMaxRamMb);
        if (clamped != value)
        {
            MaxRamMb = clamped;
            return;
        }

        if (clamped < MinRamMb)
        {
            MinRamMb = clamped;
        }
    }

    private async Task ReloadModsCoreAsync()
    {
        var mods = await _modsService.ListAsync(_instanceId);
        SelectedMod = null;
        Mods.Clear();
        foreach (var mod in mods)
        {
            Mods.Add(new ModItemViewModel(mod, ToggleModAsync));
        }

        OnPropertyChanged(nameof(HasNoMods));
    }

    private async Task<bool> ToggleModAsync(ModItemViewModel mod, bool enabled)
    {
        if (mod.IsManaged)
        {
            var blocked = $"'{mod.Name}' é gerenciado pelo modpack e não pode ser desabilitado.";
            SetError(blocked);
            mod.ReportError(blocked);
            return false;
        }

        if (IsBusy)
        {
            mod.ReportError("Aguarde a operação atual terminar.");
            return false;
        }

        BeginBusy();
        try
        {
            await _modsService.ToggleAsync(_instanceId, mod.FileName);
            await ReloadModsCoreAsync();
            SetStatus(enabled
                ? $"Mod '{mod.Name}' habilitado."
                : $"Mod '{mod.Name}' desabilitado.");
            return true;
        }
        catch (Exception exception)
        {
            var message = $"Não foi possível alterar '{mod.Name}': {exception.Message}";
            SetError(message);
            mod.ReportError(message);
            return false;
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task<bool> RunModOperationAsync(
        Func<Task> operation,
        string successMessage,
        string errorPrefix)
    {
        BeginBusy();
        HasError = false;
        StatusMessage = "Atualizando mods...";
        try
        {
            await operation();
            await ReloadModsCoreAsync();
            SetStatus(successMessage);
            return true;
        }
        catch (Exception exception)
        {
            SetError($"{errorPrefix}: {exception.Message}");
            return false;
        }
        finally
        {
            EndBusy();
        }
    }

    private JavaRuntimeItemViewModel? FindOrAddJava(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        var path = executablePath.Trim();
        var item = JavaRuntimes.FirstOrDefault(runtime => SamePath(runtime.ExecutablePath, path));
        if (item is null)
        {
            item = new JavaRuntimeItemViewModel(path);
            JavaRuntimes.Add(item);
        }

        return item;
    }

    private void SetStatus(string message)
    {
        HasError = false;
        StatusMessage = message;
    }

    private void SetError(string message)
    {
        HasError = true;
        StatusMessage = message;
    }

    private void BeginBusy()
    {
        _busyDepth++;
        IsBusy = true;
    }

    private void EndBusy()
    {
        if (_busyDepth > 0 && --_busyDepth == 0)
        {
            IsBusy = false;
        }
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            left,
            right,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
