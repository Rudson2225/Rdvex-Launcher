using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Instances;

namespace RedeNerd.Launcher.Core.Application.Instances;

/// <summary>
/// Commit de arquivos de uma operacao ja baixada (update/repair), com rollback
/// em memoria.
///
/// <para>
/// Cada escrita e um par de renomes dentro da mesma instancia:
/// <c>antigo → .rn/rollback/…</c> seguido de <c>.rn/staging-…/novo → final</c>.
/// Como os renomes sao na mesma particao, ou acontecem ou nao — nao existe
/// "arquivo pela metade". Se qualquer passo falhar, <see cref="Rollback"/>
/// desfaz os pares na ordem inversa e o disco volta ao estado anterior.
/// </para>
///
/// <para>
/// Alem de desfazer erros, o journal cobre cancelamento no meio do commit. O
/// que ele <b>nao</b> cobre e crash do processo (memoria perdida com ela);
/// para esse caso o plano e gravar o journal em <c>.rn/journal.json</c> antes
/// de cada movimento — verestruturacao de recuperacao pendente no roadmap.
/// </para>
/// </summary>
public sealed class InstanceCommit
{
    private readonly IFileSystem _fileSystem;
    private readonly string _instanceDirectory;
    private readonly ILauncherLog _log;
    private readonly List<FileMove> _moves = [];

    public InstanceCommit(IFileSystem fileSystem, string instanceDirectory, ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceDirectory);

        _fileSystem = fileSystem;
        _instanceDirectory = instanceDirectory;
        _log = log ?? NullLauncherLog.Instance;
    }

    /// <summary>Quantidade de movimentos ainda nao desfeitos.</summary>
    public int PendingMoveCount => _moves.Count;

    /// <summary>
    /// Tira o arquivo vivo de cena para o rollback dir. Se ele nao existe,
    /// nao faz nada — remover o que ja nao esta la nao e erro.
    /// </summary>
    public void Park(string relativePath)
    {
        var live = InstanceLayout.ResolveFile(_instanceDirectory, relativePath);
        if (!_fileSystem.FileExists(live))
        {
            return;
        }

        var parked = InstanceLayout.ResolveFile(
            _instanceDirectory,
            RelativeToInternal(relativePath, InstanceLayout.RollbackDirectoryName));

        EnsureParent(parked);
        _fileSystem.MoveFile(live, parked, overwrite: true);
        _moves.Add(new FileMove(live, parked));
    }

    /// <summary>Move o arquivo novo do staging para o caminho vivo (estacionando o antigo antes).</summary>
    public void Place(string relativePath, string stagingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);

        var staged = InstanceLayout.ResolveFile(stagingDirectory, relativePath);
        if (!_fileSystem.FileExists(staged))
        {
            throw new LauncherException(
                LauncherErrorCode.FileMissing,
                $"Arquivo novo ausente no staging: {relativePath}",
                new Dictionary<string, string> { ["file"] = relativePath });
        }

        Park(relativePath);

        var live = InstanceLayout.ResolveFile(_instanceDirectory, relativePath);
        EnsureParent(live);
        _fileSystem.MoveFile(staged, live, overwrite: true);
        _moves.Add(new FileMove(staged, live));
    }

    /// <summary>
    /// Desfaz tudo na ordem inversa. Falha em um movimento individual nao
    /// aborta os demais: quanto mais voltar, melhor o disco fica — e o log
    /// leva o que nao deu.
    /// </summary>
    public void Rollback()
    {
        for (var index = _moves.Count - 1; index >= 0; index--)
        {
            var move = _moves[index];
            try
            {
                if (!_fileSystem.FileExists(move.To))
                {
                    continue;
                }

                EnsureParent(move.From);
                _fileSystem.MoveFile(move.To, move.From, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _log.Error(
                    "commit",
                    $"Rollback nao desfez '{move.To}': {exception.Message}",
                    exception);
            }
        }

        _moves.Clear();
    }

    /// <summary>
    /// Descarta a lixeira de rollback depois que o commit deu certo. Melhor
    /// esforco: sujeira em <c>.rn/rollback</c> nao pode derrubar uma operacao
    /// que ja foi concluida.
    /// </summary>
    public void Cleanup()
    {
        _moves.Clear();

        var rollbackDirectory = InstanceLayout.GetStagingDirectoryInsideInstance(
            _instanceDirectory,
            InstanceLayout.RollbackDirectoryName);

        try
        {
            if (_fileSystem.DirectoryExists(rollbackDirectory))
            {
                _fileSystem.DeleteDirectory(rollbackDirectory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning("commit", $"Rollback dir nao pôde ser limpo: {exception.Message}");
        }
    }

    private static string RelativeToInternal(string relativePath, string leaf) =>
        $"{InstanceLayout.InternalDirectoryName}/{leaf}/{relativePath}";

    private void EnsureParent(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            _fileSystem.CreateDirectory(parent);
        }
    }

    private readonly record struct FileMove(string From, string To);
}
