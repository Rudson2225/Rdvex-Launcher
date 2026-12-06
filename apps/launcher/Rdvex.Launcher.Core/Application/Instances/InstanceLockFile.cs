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
/// <para>
/// <c>instance.launch.lock</c> e a reserva de quem esta iniciando a instancia.
/// Ela e criada <b>antes</b> do <c>Process.Start</c> com <see cref="FileMode.CreateNew"/>:
/// e a unica criacao exclusiva do BCL e evita duas JVMs na mesma instancia sem
/// depender de lock de SO. O arquivo descreve o PID do launcher e o instante da
/// reserva para que uma reserva orfa (crash) possa ser descartada.
/// </para>
/// </summary>
public static class InstanceLockFile
{
    /// <summary>Reserva de lancamento. Fica ao lado de <c>instance.lock</c>.</summary>
    public const string LaunchReservationFileName = "instance.launch.lock";

    /// <summary>
    /// Idade maxima de uma reserva sem dono vivo. Cobre a resolucao de Java e o
    /// <c>Process.Start</c>; passou disso, o launcher que reservou morreu.
    /// </summary>
    public static readonly TimeSpan LaunchReservationLifetime = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>Conteudo de <c>instance.launch.lock</c>: quem reservou e quando.</summary>
    public sealed record LaunchReservation
    {
        public required int Pid { get; init; }

        public required DateTimeOffset StartedAtUtc { get; init; }
    }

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

    public static string GetLaunchReservationPath(string instanceDirectory) =>
        Path.Combine(instanceDirectory, LaunchReservationFileName);

    /// <summary>
    /// Tenta criar a reserva de lancamento. Falso quando ja existe outra reserva
    /// viva; a criacao e exclusiva, entao apenas um lancamento pode vencer a corrida.
    /// Reserva mais velha que <see cref="LaunchReservationLifetime"/> e descartada
    /// antes da nova tentativa (dono anterior caiu).
    /// </summary>
    /// <remarks>
    /// Usa <see cref="FileMode.CreateNew"/> direto do BCL porque
    /// <see cref="IFileSystem"/> nao expoe criacao exclusiva (OpenCreate trunca).
    /// O arquivo e pequeno e vive no mesmo diretorio que o resto da instancia.
    /// </remarks>
    public static bool TryAcquireLaunchReservation(
        string instanceDirectory,
        int launcherProcessId,
        DateTimeOffset startedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);

        Directory.CreateDirectory(instanceDirectory);

        return TryCreateLaunchReservation(instanceDirectory, launcherProcessId, startedAtUtc)
            || (TryDiscardStaleLaunchReservation(instanceDirectory, startedAtUtc)
                && TryCreateLaunchReservation(instanceDirectory, launcherProcessId, startedAtUtc));
    }

    private static bool TryCreateLaunchReservation(
        string instanceDirectory,
        int launcherProcessId,
        DateTimeOffset startedAtUtc)
    {
        var reservationPath = GetLaunchReservationPath(instanceDirectory);
        var json = JsonSerializer.Serialize(
            new LaunchReservation { Pid = launcherProcessId, StartedAtUtc = startedAtUtc },
            SerializerOptions);

        FileStream stream;
        try
        {
            stream = new FileStream(
                reservationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
        }
        catch (IOException) when (File.Exists(reservationPath))
        {
            return false; // reserva de outro lancamento, nao nossa
        }

        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            return true;
        }
        catch
        {
            // A criacao exclusiva venceu a corrida; a limpeza agora e nossa.
            TryDeletePath(reservationPath);
            throw;
        }
    }

    /// <summary>
    /// Remove a reserva expirada. O move para um nome unico e a operacao exclusiva:
    /// de dois launchers que veem a mesma reserva velha, so um consegue quebra-la.
    /// A idade vem do mtime porque uma reserva truncada por crash nao tem JSON confiavel.
    /// </summary>
    private static bool TryDiscardStaleLaunchReservation(string instanceDirectory, DateTimeOffset now)
    {
        var reservationPath = GetLaunchReservationPath(instanceDirectory);
        if (!File.Exists(reservationPath))
        {
            return true;
        }

        DateTime lastWriteUtc;
        try
        {
            lastWriteUtc = File.GetLastWriteTimeUtc(reservationPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (now.UtcDateTime - lastWriteUtc <= LaunchReservationLifetime)
        {
            return false;
        }

        var stalePath = reservationPath + "." + Guid.NewGuid().ToString("N") + ".stale";
        try
        {
            File.Move(reservationPath, stalePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false; // outro launcher quebrou a reserva primeiro
        }

        try
        {
            File.Delete(stalePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort: arquivo .stale orfao nao bloqueia mais nada.
        }

        return true;
    }

    /// <summary>Le a reserva. Nulo quando ausente ou ilegivel (escrita em andamento ou crash).</summary>
    public static LaunchReservation? TryReadLaunchReservation(
        IFileSystem fileSystem,
        string instanceDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);

        var reservationPath = GetLaunchReservationPath(instanceDirectory);
        if (!fileSystem.FileExists(reservationPath))
        {
            return null;
        }

        try
        {
            using var stream = fileSystem.OpenRead(reservationPath);
            using var reader = new StreamReader(stream);
            var reservation = JsonSerializer.Deserialize<LaunchReservation>(reader.ReadToEnd(), SerializerOptions);

            return reservation is { Pid: > 0 } && reservation.StartedAtUtc != default
                ? reservation
                : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Remove a reserva de lancamento, se existir.</summary>
    public static void DeleteLaunchReservation(IFileSystem fileSystem, string instanceDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);

        TryDelete(fileSystem, GetLaunchReservationPath(instanceDirectory));
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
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
