using System.Buffers;

namespace RedeNerd.Launcher.Core.Infrastructure.FileSystem;

/// <summary>
/// Implementacao portatil de <see cref="Abstractions.IFileSystem"/> sobre o BCL.
///
/// <para>
/// Nao e um adapter de plataforma: <c>System.IO</c> existe em Windows, Linux,
/// macOS e Android. Por isso ela mora dentro do Core e e o padrao que os testes
/// usam. O que e especifico de SO (permissoes do Android, espaco de usuarios)
/// continua sendo papel de um adapter externo que substitui esta classe.
/// </para>
/// <para>
/// Excecoes sao as do proprio BCL (FileNotFoundException etc.): quem quer erro
/// tipado do launcher envolve com <c>LauncherException.From</c> na fronteira do servico.
/// </para>
/// </summary>
public sealed class SystemFileSystem : Abstractions.IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteDirectory(string path, bool recursive) => Directory.Delete(path, recursive);

    public void MoveFile(string source, string destination, bool overwrite)
    {
        if (overwrite && File.Exists(destination))
        {
            File.Delete(destination);
        }

        File.Move(source, destination);
    }

    public void MoveDirectory(string source, string destination) => Directory.Move(source, destination);

    public void CopyFile(string source, string destination, bool overwrite) =>
        File.Copy(source, destination, overwrite);

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recursive) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(
                directory,
                searchPattern,
                recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList()
            : [];

    public IReadOnlyList<string> EnumerateDirectories(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateDirectories(directory).ToList()
            : [];

    public Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    public Stream OpenCreate(string path) =>
        new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);

    public Stream OpenAppend(string path) =>
        new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);

    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(path, cancellationToken);

    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken) =>
        File.WriteAllTextAsync(path, contents, cancellationToken);

    public void FlushToDisk(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream is FileStream fileStream)
        {
            fileStream.Flush(flushToDisk: true);
        }
        else
        {
            stream.Flush();
        }
    }

    public void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp) =>
        File.SetLastWriteTimeUtc(path, timestamp.UtcDateTime);

    public DateTimeOffset GetLastWriteTimeUtc(string path) =>
        File.GetLastWriteTimeUtc(path);
}

/// <summary>Buffer em pool para streams de hash/download — evita 80 KB de LOH por arquivo.</summary>
internal static class TransferBuffer
{
    public const int DefaultSize = 81_920;

    public static byte[] Rent(int size) => ArrayPool<byte>.Shared.Rent(size);

    public static void Return(byte[] buffer) => ArrayPool<byte>.Shared.Return(buffer);
}
