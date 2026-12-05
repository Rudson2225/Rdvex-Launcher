using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RedeNerd.Launcher.Core.Abstractions;

namespace RedeNerd.Launcher.Desktop.Platform.Linux;

/// <summary>
/// Implementação Linux de <see cref="IFileSystem"/>.
/// Operações de arquivo como o Core precisa: rename atômico, flush, enumeração, links.
/// </summary>
public sealed class LinuxFileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path)
    {
        Directory.CreateDirectory(path);
    }

    public void DeleteFile(string path)
    {
        if (FileExists(path))
        {
            File.Delete(path);
        }
    }

    public void DeleteDirectory(string path, bool recursive)
    {
        if (DirectoryExists(path))
        {
            Directory.Delete(path, recursive);
        }
    }

    public void MoveFile(string source, string destination, bool overwrite)
    {
        var destDir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }
        if (overwrite && FileExists(destination))
        {
            File.Delete(destination);
        }
        File.Move(source, destination);
    }

    public void MoveDirectory(string source, string destination)
    {
        var destDir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }
        Directory.Move(source, destination);
    }

    public void CopyFile(string source, string destination, bool overwrite)
    {
        var destDir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }
        File.Copy(source, destination, overwrite);
    }

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recursive)
    {
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        return Directory.EnumerateFiles(directory, searchPattern, option)
            .Select(f => f[(directory.Length + 1)..])
            .ToList();
    }

    public IReadOnlyList<string> EnumerateDirectories(string directory)
    {
        return Directory.EnumerateDirectories(directory)
            .Select(d => Path.GetFileName(d)!)
            .ToList();
    }

    public Stream OpenRead(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
    }

    public Stream OpenCreate(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
    }

    public Stream OpenAppend(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        return new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
    }

    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken)
    {
        return File.ReadAllTextAsync(path, cancellationToken);
    }

    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        return File.WriteAllTextAsync(path, contents, cancellationToken);
    }

    public void FlushToDisk(Stream stream)
    {
        stream.Flush();
        if (stream is FileStream fs)
        {
            fs.Flush(true);
        }
    }

    public void SetLastWriteTimeUtc(string path, DateTimeOffset timestamp)
    {
        File.SetLastWriteTimeUtc(path, timestamp.UtcDateTime);
    }

    public DateTimeOffset GetLastWriteTimeUtc(string path)
    {
        return File.GetLastWriteTimeUtc(path);
    }
}
