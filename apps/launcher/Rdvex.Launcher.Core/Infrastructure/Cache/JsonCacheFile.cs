using System.Text.Json;

namespace Rdvex.Launcher.Core.Infrastructure.Cache;

/// <summary>
/// Cache local em JSON com versao de schema e instante da coleta.
///
/// <para>
/// Leitura tolerante: arquivo ausente, JSON quebrado, schema desconhecido ou
/// campos faltando devolvem <c>false</c> e o chamador segue para a rede.
/// Gravacao atomica por arquivo temporario + move no mesmo diretorio, para um
/// crash no meio da escrita nao deixar cache pela metade.
/// </para>
/// </summary>
internal static class JsonCacheFile
{
    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static bool TryRead<T>(
        string path,
        int schemaVersion,
        out IReadOnlyList<T> items,
        out DateTimeOffset fetchedAt)
    {
        items = [];
        fetchedAt = default;

        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var payload = JsonSerializer.Deserialize<CachePayload<T>>(
                File.ReadAllText(path),
                SerializerOptions);

            if (payload is null ||
                payload.SchemaVersion != schemaVersion ||
                payload.Items is null)
            {
                return false;
            }

            items = payload.Items;
            fetchedAt = payload.FetchedAt;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    public static bool Write<T>(
        string path,
        int schemaVersion,
        IReadOnlyList<T> items,
        DateTimeOffset fetchedAt)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = path + ".tmp";
            var payload = new CachePayload<T>
            {
                SchemaVersion = schemaVersion,
                FetchedAt = fetchedAt,
                Items = items.ToArray(),
            };

            File.WriteAllText(tempPath, JsonSerializer.Serialize(payload, SerializerOptions));
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private sealed class CachePayload<T>
    {
        public int SchemaVersion { get; init; }

        public DateTimeOffset FetchedAt { get; init; }

        public T[]? Items { get; init; }
    }
}
