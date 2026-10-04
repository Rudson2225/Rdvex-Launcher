namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>
/// Sistema de arquivos, como o Core precisa dele.
///
/// <para>
/// Abstracao obrigatoria (regra do Core): o mesmo codigo de install/repair roda
/// sobre disco local no desktop e sobre armazenamento com escopo proprio no
/// Android, onde "mover diretorio" ou "apagar diretorio inteiro" podem nao ser
/// permitidos. O Core conhece esta interface; quem conhece o SO e o adapter.
/// </para>
/// <para>
/// Caminhos passados por aqui ja sao caminhos da plataforma (absolutos),
/// resolvidos por <see cref="Domain.Paths.PathRule.ResolveUnder"/>.
/// </para>
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    void DeleteFile(string path);

    void DeleteDirectory(string path, bool recursive);

    void MoveFile(string source, string destination, bool overwrite);

    void MoveDirectory(string source, string destination);

    void CopyFile(string source, string destination, bool overwrite);

    long GetFileLength(string path);

    IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recursive);

    IReadOnlyList<string> EnumerateDirectories(string directory);

    /// <summary>Leitura compartilhada. O chamador e dono do stream.</summary>
    Stream OpenRead(string path);

    /// <summary>Cria ou trunca. Para escrita atomica o padrao e gravar em temp e <see cref="MoveFile"/>.</summary>
    Stream OpenCreate(string path);

    /// <summary>Abre para anexo (cria se nao existir) — base do download com resume.</summary>
    Stream OpenAppend(string path);

    Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken);

    Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken);

    /// <summary>Descarrega para o disco estavel. Exigido antes de confiar em um manifest gravado.</summary>
    void FlushToDisk(Stream stream);

    void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp);

    DateTimeOffset GetLastWriteTimeUtc(string path);
}
