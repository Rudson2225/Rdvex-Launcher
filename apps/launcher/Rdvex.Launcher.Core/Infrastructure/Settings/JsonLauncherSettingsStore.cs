using System.Text.Json;
using Rdvex.Launcher.Core.Abstractions.Settings;
using Rdvex.Launcher.Core.Infrastructure.Paths;

namespace Rdvex.Launcher.Core.Infrastructure.Settings;

/// <summary>
/// Store JSON das preferencias do launcher.
///
/// <para>
/// O arquivo fica em <c>&lt;ApplicationData&gt;/RdvexLauncher/settings.json</c>.
/// Leitura tolerante: arquivo ausente, JSON quebrado ou valores invalidos
/// devolvem os defaults em vez de derrubar o startup. Gravacao atomica por
/// arquivo temporario + move no mesmo diretorio.
/// </para>
/// </summary>
public sealed class JsonLauncherSettingsStore : ILauncherSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _settingsPath;

    /// <param name="settingsFilePath">
    /// Caminho do arquivo; nulo usa <see cref="DefaultSettingsPath"/>. Injetavel
    /// para testes e para um host que queira manter as preferencias junto do
    /// diretorio de dados.
    /// </param>
    public JsonLauncherSettingsStore(string? settingsFilePath = null)
    {
        _settingsPath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? DefaultSettingsPath
            : settingsFilePath;
    }

    public static string DefaultSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        DefaultPathProvider.LauncherDirectoryName,
        "settings.json");

    public string SettingsPath => _settingsPath;

    public LauncherSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new LauncherSettings();
            }

            var json = File.ReadAllText(_settingsPath);
            return Sanitize(JsonSerializer.Deserialize<LauncherSettings>(json, SerializerOptions));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            return new LauncherSettings();
        }
    }

    public void Save(LauncherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = Sanitize(settings);
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // tmp + move no mesmo diretorio: um crash no meio da escrita nao deixa
        // settings.json pela metade.
        var tempPath = _settingsPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, SerializerOptions));
        File.Move(tempPath, _settingsPath, overwrite: true);
    }

    /// <summary>
    /// Memoria fora da faixa 256..65536 MB e limitada aos extremos; valores nao
    /// positivos ou Min &gt; Max continuam voltando aos defaults. Caminhos em
    /// branco viram null. Um campo invalido nao descarta os outros.
    /// </summary>
    private static LauncherSettings Sanitize(LauncherSettings? settings)
    {
        if (settings is null)
        {
            return new LauncherSettings();
        }

        var minimum = Math.Clamp(
            settings.MinMemoryMb,
            LauncherSettings.MinimumAllowedMemoryMb,
            LauncherSettings.MaximumAllowedMemoryMb);
        var maximum = Math.Clamp(
            settings.MaxMemoryMb,
            LauncherSettings.MinimumAllowedMemoryMb,
            LauncherSettings.MaximumAllowedMemoryMb);

        var memoryIsValid =
            settings.MinMemoryMb > 0 &&
            settings.MaxMemoryMb > 0 &&
            minimum <= maximum;

        return new LauncherSettings
        {
            MinMemoryMb = memoryIsValid ? minimum : LauncherSettings.DefaultMinMemoryMb,
            MaxMemoryMb = memoryIsValid ? maximum : LauncherSettings.DefaultMaxMemoryMb,
            DataDirectoryOverride = NullIfBlank(settings.DataDirectoryOverride),
            JavaExecutableOverride = NullIfBlank(settings.JavaExecutableOverride),
        };
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
