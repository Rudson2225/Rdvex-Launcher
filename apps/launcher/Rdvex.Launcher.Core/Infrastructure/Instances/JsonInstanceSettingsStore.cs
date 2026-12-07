using System.Text;
using System.Text.Json;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;

namespace Rdvex.Launcher.Core.Infrastructure.Instances;

/// <summary>
/// Store JSON das preferencias por instancia em
/// <c>&lt;instancia&gt;/instance-settings.json</c>.
///
/// <para>
/// Fica na raiz da instancia, nunca em <c>.rn</c>: repair/update recriam o
/// diretorio interno, e uma preferencia do jogador nao pode sumir junto com
/// staging. Leitura tolerante (arquivo ausente, JSON quebrado, schema
/// desconhecido ou valor fora da faixa devolvem defaults) e gravacao atomica
/// por temporario + move no mesmo diretorio.
/// </para>
/// </summary>
public sealed class JsonInstanceSettingsStore : IInstanceSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IPathProvider _paths;
    private readonly IFileSystem _fileSystem;

    public JsonInstanceSettingsStore(IPathProvider paths, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _paths = paths;
        _fileSystem = fileSystem;
    }

    /// <summary>Caminho do arquivo de uma instancia. Util para diagnostico e testes.</summary>
    public string GetSettingsPath(string instanceId) =>
        InstanceLayout.GetSettingsPath(_paths.GetInstanceDirectory(instanceId));

    public async Task<InstanceSettings> LoadAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        var settingsPath = GetSettingsPath(instanceId);
        if (!_fileSystem.FileExists(settingsPath))
        {
            return new InstanceSettings();
        }

        try
        {
            var json = await _fileSystem
                .ReadAllTextAsync(settingsPath, cancellationToken)
                .ConfigureAwait(false);

            var settings = JsonSerializer.Deserialize<InstanceSettings>(json, SerializerOptions);
            if (settings is null || settings.SchemaVersion != InstanceSettings.CurrentSchemaVersion)
            {
                return new InstanceSettings();
            }

            return Sanitize(settings);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            return new InstanceSettings();
        }
    }

    public async Task SaveAsync(
        string instanceId,
        InstanceSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var instanceDirectory = _paths.GetInstanceDirectory(instanceId);
        var settingsPath = InstanceLayout.GetSettingsPath(instanceDirectory);
        var tempPath = settingsPath + ".tmp";
        try
        {
            // A pasta pode nao existir num host que salva antes do manifest; o
            // InstanceStore so lista quem tem instance.json, entao nao vira
            // instancia fantasma na UI.
            _fileSystem.CreateDirectory(instanceDirectory);

            var payload = JsonSerializer.Serialize(Sanitize(settings), SerializerOptions);
            await using (var stream = _fileSystem.OpenCreate(tempPath))
            {
                var bytes = Encoding.UTF8.GetBytes(payload);
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                _fileSystem.FlushToDisk(stream);
            }

            _fileSystem.MoveFile(tempPath, settingsPath, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (Exception exception) when (exception is not LauncherException)
        {
            TryDelete(tempPath);
            throw LauncherException.From(exception, "salvar preferencias da instancia");
        }
    }

    /// <summary>
    /// Memoria nao positiva vira nulo (usar global); fora da faixa e limitada aos
    /// extremos; Min &gt; Max descarta os dois. Um campo invalido nao descarta os
    /// outros. Caminhos/argumentos em branco viram nulo.
    /// </summary>
    private static InstanceSettings Sanitize(InstanceSettings settings)
    {
        var minimum = NormalizeMemory(settings.MinMemoryMb);
        var maximum = NormalizeMemory(settings.MaxMemoryMb);

        if (minimum is { } min && maximum is { } max && min > max)
        {
            minimum = null;
            maximum = null;
        }

        return new InstanceSettings
        {
            SchemaVersion = InstanceSettings.CurrentSchemaVersion,
            MinMemoryMb = minimum,
            MaxMemoryMb = maximum,
            JavaExecutablePath = NullIfBlank(settings.JavaExecutablePath),
            AdditionalJvmArguments = NullIfBlank(settings.AdditionalJvmArguments),
        };
    }

    private static int? NormalizeMemory(int? value) =>
        value is > 0
            ? Math.Clamp(
                value.Value,
                InstanceSettings.MinimumAllowedMemoryMb,
                InstanceSettings.MaximumAllowedMemoryMb)
            : null;

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void TryDelete(string path)
    {
        try
        {
            if (_fileSystem.FileExists(path))
            {
                _fileSystem.DeleteFile(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Temporario orfao nao pode esconder a falha original.
        }
    }
}
