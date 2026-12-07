using System.Globalization;
using System.Text;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;

namespace Rdvex.Launcher.Core.Application.Instances;

/// <summary>
/// Ciclo de vida de uma instancia: duplicar, renomear e excluir.
///
/// <para>
/// <b>Duplicar</b> copia a arvore para o staging externo, grava o novo
/// <c>instance.json</c> ali e so entao move o diretorio inteiro para
/// <c>instances/&lt;novo-id&gt;</c>. Uma copia interrompida nunca aparece na
/// listagem: ou o diretorio final existe completo, ou nao existe.
/// </para>
/// <para>
/// <b>Excluir</b> recusa instancia rodando, valida que o caminho continua sob
/// <c>instances/</c> e nunca segue um link simbolico na raiz da instancia.
/// Instancia ja ausente e sucesso idempotente, nao erro.
/// </para>
/// </summary>
public sealed class InstanceLifecycleService
{
    public const int MaxInstanceNameLength = 120;

    private const string DuplicateNameSuffix = " (cópia)";
    private const int MaxIdAttempts = 10_000;

    private readonly InstanceStore _store;
    private readonly IFileSystem _fileSystem;
    private readonly IInstanceRuntimeProbe? _runtime;
    private readonly ILauncherLog _log;

    public InstanceLifecycleService(
        InstanceStore store,
        IFileSystem fileSystem,
        IInstanceRuntimeProbe? runtime = null,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _store = store;
        _fileSystem = fileSystem;
        _runtime = runtime;
        _log = log ?? NullLauncherLog.Instance;
    }

    /// <summary>
    /// Cria uma copia completa da instancia com novo ID e novo manifest.
    /// <paramref name="newName"/> nulo usa "&lt;nome&gt; (cópia)".
    /// </summary>
    public async Task<LauncherManifest> DuplicateAsync(
        string instanceId,
        string? newName,
        CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        var source = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);

        var name = NormalizeName(newName ?? source.InstanceName + DuplicateNameSuffix);
        var newId = BuildUniqueId(name, instanceId + "-copy");
        var sourceDirectory = _store.GetInstanceDirectory(instanceId);
        var destinationDirectory = _store.GetInstanceDirectory(newId);

        // Staging fora da arvore final, como no install: um crash no meio da
        // copia deixa lixo oculto em .staging, nunca uma instancia listavel.
        var stagingDirectory = InstanceLayout.GetStagingDirectory(
            _store.Paths.InstancesDirectory,
            "duplicate-" + Guid.NewGuid().ToString("N"));

        var duplicate = source with
        {
            InstanceId = newId,
            InstanceName = name,
            LastVerifiedAt = null,
            ContentHash = null,
        };

        try
        {
            CopyDirectory(sourceDirectory, stagingDirectory, isRoot: true, []);
            var stored = await _store.SaveAsync(stagingDirectory, duplicate, cancellationToken).ConfigureAwait(false);
            _fileSystem.MoveDirectory(stagingDirectory, destinationDirectory);

            _log.Info("instances", $"Instancia '{instanceId}' duplicada como '{newId}' ({name}).");
            return stored;
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(stagingDirectory);
            _log.Info("instances", $"Duplicacao de '{instanceId}' cancelada; staging descartado.");
            throw;
        }
        catch (Exception exception)
        {
            TryDeleteDirectory(stagingDirectory);
            var mapped = LauncherException.From(exception, "duplicate");
            _log.Warning("instances", $"Duplicacao de '{instanceId}' falhou e foi revertida: {mapped.Code}");
            throw mapped;
        }
    }

    /// <summary>Troca apenas o <see cref="LauncherManifest.InstanceName"/>; ID e pasta ficam intactos.</summary>
    public async Task<LauncherManifest> RenameAsync(
        string instanceId,
        string newName,
        CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        var name = NormalizeName(newName);
        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);

        try
        {
            var stored = await _store
                .SaveAsync(
                    _store.GetInstanceDirectory(instanceId),
                    manifest with { InstanceName = name },
                    cancellationToken)
                .ConfigureAwait(false);

            _log.Info("instances", $"Instancia '{instanceId}' renomeada para '{name}'.");
            return stored;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            var mapped = LauncherException.From(exception, "rename");
            _log.Warning("instances", $"Falha ao renomear a instancia '{instanceId}': {mapped.Code}");
            throw mapped;
        }
    }

    /// <summary>
    /// Remove a instancia inteira. Idempotente quando a pasta ja nao existe;
    /// recusa com <see cref="LauncherErrorCode.InvalidState"/> se a JVM estiver
    /// viva (status do runtime ou lock presente).
    /// </summary>
    public async Task DeleteAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        InstanceIdRule.EnsureValid(instanceId);
        var directory = _store.GetInstanceDirectory(instanceId);

        if (!_fileSystem.DirectoryExists(directory))
        {
            _log.Info("instances", $"Exclusao de '{instanceId}' ignorada: a instancia ja nao existe.");
            return;
        }

        if (_runtime is not null)
        {
            var status = await _runtime.GetStatusAsync(instanceId, cancellationToken).ConfigureAwait(false);
            if (status.IsRunning)
            {
                throw Running(instanceId);
            }
        }

        // Sem probe (ou depois da reconciliacao) o lock e a unica prova local de
        // que ha uma JVM; reserva recente cobre o intervalo antes do Process.Start.
        if (_fileSystem.FileExists(InstanceLayout.GetLockPath(directory)) ||
            HasFreshLaunchReservation(directory))
        {
            throw Running(instanceId);
        }

        EnsureSafeToDelete(directory);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _fileSystem.DeleteDirectory(directory, recursive: true);
            _log.Info("instances", $"Instancia '{instanceId}' excluida.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var mapped = LauncherException.From(exception, "delete");
            _log.Warning("instances", $"Falha ao excluir a instancia '{instanceId}': {mapped.Code}");
            throw mapped;
        }
    }

    /// <summary>Slug do nome; sem slug utilizavel, cai no fallback baseado no ID de origem.</summary>
    private string BuildUniqueId(string name, string fallback)
    {
        var baseId = Slug(name);
        if (baseId.Length == 0)
        {
            baseId = Slug(fallback);
        }

        if (baseId.Length == 0)
        {
            baseId = "instance";
        }

        if (baseId.Length > InstanceIdRule.MaxLength)
        {
            baseId = baseId[..InstanceIdRule.MaxLength].TrimEnd('-');
        }

        if (IsAvailable(baseId))
        {
            return baseId;
        }

        for (var suffix = 2; suffix < MaxIdAttempts; suffix++)
        {
            var suffixText = "-" + suffix.ToString(CultureInfo.InvariantCulture);
            var keep = InstanceIdRule.MaxLength - suffixText.Length;
            var candidate = (baseId.Length > keep ? baseId[..keep] : baseId).TrimEnd('-') + suffixText;
            if (IsAvailable(candidate))
            {
                return candidate;
            }
        }

        throw new LauncherException(
            LauncherErrorCode.InvalidState,
            $"Nao foi possivel gerar um identificador unico para a copia de '{name}'.",
            new Dictionary<string, string> { ["name"] = name });
    }

    private bool IsAvailable(string instanceId) =>
        InstanceIdRule.IsValid(instanceId) &&
        !_fileSystem.DirectoryExists(_store.GetInstanceDirectory(instanceId));

    private static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                "O nome da instancia nao pode ser vazio.",
                new Dictionary<string, string> { ["name"] = name ?? string.Empty });
        }

        if (trimmed.Length > MaxInstanceNameLength)
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                $"O nome da instancia deve ter no maximo {MaxInstanceNameLength} caracteres.",
                new Dictionary<string, string> { ["name"] = trimmed });
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                "O nome da instancia nao pode conter caracteres de controle.",
                new Dictionary<string, string> { ["name"] = trimmed });
        }

        return trimmed;
    }

    /// <summary>
    /// Copia recursiva sem seguir o mesmo diretorio duas vezes (link circular) e
    /// sem os artefatos que pertencem ao runtime, nao ao conteudo do jogo.
    /// </summary>
    private void CopyDirectory(string sourceDirectory, string destinationDirectory, bool isRoot, HashSet<string> visited)
    {
        var identity = ResolvePath(sourceDirectory);
        if (!visited.Add(identity))
        {
            _log.Warning("instances", $"Diretorio repetido ignorado na copia: {sourceDirectory}");
            return;
        }

        _fileSystem.CreateDirectory(destinationDirectory);

        foreach (var file in _fileSystem.EnumerateFiles(sourceDirectory, "*", recursive: false))
        {
            var name = Path.GetFileName(file);
            if (isRoot && IsTransientAtRoot(name))
            {
                continue;
            }

            _fileSystem.CopyFile(file, Path.Combine(destinationDirectory, name), overwrite: false);
        }

        foreach (var directory in _fileSystem.EnumerateDirectories(sourceDirectory))
        {
            var name = Path.GetFileName(directory);
            if (isRoot && IsTransientAtRoot(name))
            {
                continue;
            }

            CopyDirectory(directory, Path.Combine(destinationDirectory, name), isRoot: false, visited);
        }
    }

    /// <summary>
    /// Locks descrevem processos da origem, <c>.rn</c> e staging/journal interno,
    /// e o manifest e reescrito no destino com o novo ID.
    /// </summary>
    private static bool IsTransientAtRoot(string name) =>
        name.Equals(InstanceLayout.InternalDirectoryName, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(InstanceLayout.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(InstanceLayout.ManifestFileName + ".tmp", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(InstanceLayout.LockFileName, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(InstanceLockFile.LaunchReservationFileName, StringComparison.OrdinalIgnoreCase);

    private static string ResolvePath(string path)
    {
        try
        {
            return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName
                ?? Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Path.GetFullPath(path);
        }
    }

    /// <summary>
    /// Prova lexical (caminho sob <c>instances/</c>) e recusa link simbolico na
    /// raiz da instancia: apagar o link apagaria o alvo, que pode estar fora.
    /// </summary>
    private void EnsureSafeToDelete(string directory)
    {
        var root = Path.GetFullPath(_store.Paths.InstancesDirectory);
        var candidate = Path.GetFullPath(directory);
        var relative = Path.GetRelativePath(root, candidate);

        if (relative is "." or ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                $"Caminho fora de instances/ recusado na exclusao: '{candidate}'.",
                new Dictionary<string, string> { ["path"] = candidate });
        }

        if (Directory.ResolveLinkTarget(candidate, returnFinalTarget: false) is not null)
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                $"A pasta da instancia e um link simbolico; exclusao recusada por seguranca: '{candidate}'.",
                new Dictionary<string, string> { ["path"] = candidate });
        }
    }

    private bool HasFreshLaunchReservation(string directory)
    {
        var reservationPath = InstanceLockFile.GetLaunchReservationPath(directory);
        if (!_fileSystem.FileExists(reservationPath))
        {
            return false;
        }

        try
        {
            // mtime, nao JSON: a reserva e criada antes de ser escrita, e uma
            // reserva truncada por crash nao tem conteudo confiavel.
            return DateTimeOffset.UtcNow - _fileSystem.GetLastWriteTimeUtc(reservationPath)
                <= InstanceLockFile.LaunchReservationLifetime;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true; // sem conseguir provar que esta velha, nao apaga
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (_fileSystem.DirectoryExists(path))
            {
                _fileSystem.DeleteDirectory(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning("instances", $"Staging '{path}' nao pode ser removido: {exception.Message}");
        }
    }

    private static LauncherException Running(string instanceId) =>
        new(
            LauncherErrorCode.InvalidState,
            $"A instancia '{instanceId}' esta rodando; feche o jogo antes de excluir.",
            new Dictionary<string, string> { ["instanceId"] = instanceId });

    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(character);
            if (char.IsAsciiLetterOrDigit(lower) || lower is '-' or '_')
            {
                builder.Append(lower);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        while (builder.Length > 0 && builder[^1] == '-')
        {
            builder.Length--;
        }

        return builder.ToString();
    }
}
