using System.Text.Json;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Instances;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Leitura e escrita de <c>instance.lock</c> sobre <see cref="IFileSystem"/>.
///
/// <para>
/// Separado de <see cref="InstanceLock"/> de proposito: o record e o contrato
/// (serializavel, validavel sem disco), esta classe e o unico lugar que conhece
/// o nome do arquivo e o caminho relativo a instancia. Quem tem um
/// <see cref="IFileSystem"/> — Core, testes, Android — usa o mesmo codigo.
/// </para>
/// <para>
/// A escrita e por arquivo temporario + move: um launcher interrompido no meio
/// do <c>WriteAllText</c> nao deixa um lock truncado apontando para um PID
/// arbitrario. O leitor ainda trata JSON invalido como lock corrompido porque
/// nenhuma escrita e atomica contra queda de energia.
/// </para>
/// </summary>
public static class InstanceLockFile
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>Le o lock da instancia. Nulo quando o arquivo nao existe.</summary>
    /// <exception cref="InvalidDataException">Arquivo existe mas o conteudo nao descreve um lock valido.</exception>
    /// <exception cref="JsonException">Arquivo existe mas nao e JSON.</exception>
    public static async Task<InstanceLock?> ReadAsync(
        IFileSystem fileSystem,
        string instanceDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);

        var lockPath = InstanceLayout.GetLockPath(instanceDirectory);
        if (!fileSystem.FileExists(lockPath))
        {
            return null;
        }

        var json = await fileSystem.ReadAllTextAsync(lockPath, cancellationToken).ConfigureAwait(false);
        var snapshot = JsonSerializer.Deserialize<InstanceLock>(json, SerializerOptions)
            ?? throw new InvalidDataException($"instance.lock vazio em '{instanceDirectory}'.");

        snapshot.Validate();
        return snapshot;
    }

    /// <summary>Grava o lock de forma atomica (temporario + move).</summary>
    public static async Task WriteAsync(
        IFileSystem fileSystem,
        string instanceDirectory,
        InstanceLock snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);
        ArgumentNullException.ThrowIfNull(snapshot);
        snapshot.Validate();

        fileSystem.CreateDirectory(instanceDirectory);

        var lockPath = InstanceLayout.GetLockPath(instanceDirectory);
        var temporaryPath = lockPath + ".tmp";
        var json = JsonSerializer.Serialize(snapshot, SerializerOptions);

        try
        {
            await fileSystem.WriteAllTextAsync(temporaryPath, json, cancellationToken).ConfigureAwait(false);
            fileSystem.MoveFile(temporaryPath, lockPath, overwrite: true);
        }
        catch
        {
            TryDelete(fileSystem, temporaryPath);
            throw;
        }
    }

    /// <summary>Remove o lock, se existir. Nunca lanca por arquivo ja ausente.</summary>
    public static void Delete(IFileSystem fileSystem, string instanceDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);

        TryDelete(fileSystem, InstanceLayout.GetLockPath(instanceDirectory));
    }

    private static void TryDelete(IFileSystem fileSystem, string path)
    {
        try
        {
            if (fileSystem.FileExists(path))
            {
                fileSystem.DeleteFile(path);
            }
        }
        catch (IOException)
        {
            // Best-effort: a proxima reconciliacao tenta de novo.
        }
        catch (UnauthorizedAccessException)
        {
            // Idem. O chamador registra o aviso quando precisa.
        }
    }
}
