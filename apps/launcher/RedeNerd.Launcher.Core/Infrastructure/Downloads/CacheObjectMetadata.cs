using System.Text.Json;
using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Errors;
using RedeNerd.Launcher.Core.Domain.Hashing;

namespace RedeNerd.Launcher.Core.Infrastructure.Downloads;

/// <summary>
/// Cache de conteudo por hash, independente de instancia.
///
/// <code>
/// cache/
///   objects/sha256/ab/ab34…       ← conteudo, identificado pelo digest
///   metadata/sha256/ab34….json    ← tamanho, origem e data de entrada
///   tmp/                          ← area de montagem (nunca visivel como objeto)
/// </code>
///
/// Duas regras tornam o cache confiavel: nada entra sem bater com a chave
/// (hash verificado na origem) e nenhuma leitura devolve objeto cujo tamanho
/// diverja do registrado — obj estranho e removido na hora, nao "consertado"
/// depois.
/// </summary>
public sealed class ContentAddressedDownloadCache : IDownloadCache
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IFileSystem _fileSystem;
    private readonly IHashVerifier _hashVerifier;
    private readonly ILauncherLog _log;

    public ContentAddressedDownloadCache(
        string rootDirectory,
        IFileSystem fileSystem,
        IHashVerifier hashVerifier,
        ILauncherLog? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(hashVerifier);

        RootDirectory = rootDirectory;
        _fileSystem = fileSystem;
        _hashVerifier = hashVerifier;
        _log = log ?? NullLauncherLog.Instance;
    }

    public string RootDirectory { get; }

    public async Task<string?> TryGetAsync(HashValue key, CancellationToken cancellationToken)
    {
        var objectPath = GetObjectPath(key);
        if (!_fileSystem.FileExists(objectPath))
        {
            return null;
        }

        var metadata = await ReadMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        var length = _fileSystem.GetFileLength(objectPath);

        if (metadata is not null && metadata.SizeBytes != length)
        {
            _log.Warning(
                "cache",
                $"Objeto do cache com tamanho incoerente; removido: {key}",
                new Dictionary<string, object?> { ["key"] = key.ToString(), ["expected"] = metadata.SizeBytes, ["actual"] = length });
            await EvictAsync(key, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (length == 0)
        {
            await EvictAsync(key, cancellationToken).ConfigureAwait(false);
            return null;
        }

        return objectPath;
    }

    public async Task PutAsync(string sourceFilePath, HashValue key, CancellationToken cancellationToken)
    {
        if (!_fileSystem.FileExists(sourceFilePath))
        {
            throw new LauncherException(
                LauncherErrorCode.FileMissing,
                "Cache: arquivo de origem nao existe.",
                new Dictionary<string, string> { ["path"] = sourceFilePath, ["key"] = key.ToString() });
        }

        var sourceLength = _fileSystem.GetFileLength(sourceFilePath);
        var existingPath = GetObjectPath(key);

        if (_fileSystem.FileExists(existingPath) && _fileSystem.GetFileLength(existingPath) == sourceLength)
        {
            return;
        }

        var actual = await _hashVerifier.ComputeFileAsync(sourceFilePath, key.Algorithm, cancellationToken).ConfigureAwait(false);
        if (!actual.Hex.Equals(key.Hex, StringComparison.Ordinal))
        {
            throw new LauncherException(
                LauncherErrorCode.HashMismatch,
                "Cache: origem nao bate com a chave; conteudo descartado.",
                new Dictionary<string, string>
                {
                    ["path"] = sourceFilePath,
                    ["expected"] = key.ToString(),
                    ["actual"] = actual.ToString(),
                });
        }

        EnsureDirectory(Path.GetDirectoryName(existingPath)!);
        var tempPath = Path.Combine(GetTempDirectory(), $"{Guid.NewGuid():N}.tmp");

        try
        {
            _fileSystem.CopyFile(sourceFilePath, tempPath, overwrite: false);

            if (_fileSystem.FileExists(existingPath))
            {
                _fileSystem.DeleteFile(existingPath);
            }

            _fileSystem.MoveFile(tempPath, existingPath, overwrite: false);
        }
        catch
        {
            if (_fileSystem.FileExists(tempPath))
            {
                try
                {
                    _fileSystem.DeleteFile(tempPath);
                }
                catch (IOException)
                {
                    // O temporario fica em tmp/ e e limpo na proxima montagem; falha
                    // de limpeza nao pode mascarar o erro original.
                }
            }

            throw;
        }

        await WriteMetadataAsync(key, sourceLength, sourceFilePath, cancellationToken).ConfigureAwait(false);
    }

    public Task EvictAsync(HashValue key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var objectPath = GetObjectPath(key);
        if (_fileSystem.FileExists(objectPath))
        {
            _fileSystem.DeleteFile(objectPath);
        }

        var metadataPath = GetMetadataPath(key);
        if (_fileSystem.FileExists(metadataPath))
        {
            _fileSystem.DeleteFile(metadataPath);
        }

        return Task.CompletedTask;
    }

    /// <summary>Caminho canônico de um objeto — usado por testes e pelo diagnostico.</summary>
    public string GetObjectPath(HashValue key)
    {
        var hex = key.Hex;
        var shard = hex[..2];
        return Path.Combine(
            RootDirectory,
            "objects",
            HashAlgorithms.ToAlgorithmName(key.Algorithm),
            shard,
            hex);
    }

    private string GetMetadataPath(HashValue key) =>
        Path.Combine(
            RootDirectory,
            "metadata",
            HashAlgorithms.ToAlgorithmName(key.Algorithm),
            key.Hex + ".json");

    private string GetTempDirectory() => Path.Combine(RootDirectory, "tmp");

    private void EnsureDirectory(string path) => _fileSystem.CreateDirectory(path);

    private async Task<CacheObjectMetadata?> ReadMetadataAsync(HashValue key, CancellationToken cancellationToken)
    {
        var metadataPath = GetMetadataPath(key);
        if (!_fileSystem.FileExists(metadataPath))
        {
            return null;
        }

        try
        {
            var json = await _fileSystem.ReadAllTextAsync(metadataPath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<CacheObjectMetadata>(json, SerializerOptions);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            _log.Warning("cache", $"Metadata ilegivel para {key}; ignorado.");
            return null;
        }
    }

    private async Task WriteMetadataAsync(HashValue key, long size, string sourcePath, CancellationToken cancellationToken)
    {
        var metadataPath = GetMetadataPath(key);
        EnsureDirectory(Path.GetDirectoryName(metadataPath)!);

        var metadata = new CacheObjectMetadata
        {
            Algorithm = HashAlgorithms.ToAlgorithmName(key.Algorithm),
            Hex = key.Hex,
            SizeBytes = size,
            StoredAtUtc = DateTimeOffset.UtcNow,
            SourcePath = sourcePath,
        };

        var tempPath = metadataPath + ".tmp";
        await _fileSystem.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(metadata, SerializerOptions), cancellationToken).ConfigureAwait(false);

        using (var stream = _fileSystem.OpenRead(tempPath))
        {
            _fileSystem.FlushToDisk(stream);
        }

        _fileSystem.MoveFile(tempPath, metadataPath, overwrite: true);
    }

    private sealed record CacheObjectMetadata
    {
        public string Algorithm { get; init; } = string.Empty;

        public string Hex { get; init; } = string.Empty;

        public long SizeBytes { get; init; }

        public DateTimeOffset StoredAtUtc { get; init; }

        public string? SourcePath { get; init; }
    }
}
