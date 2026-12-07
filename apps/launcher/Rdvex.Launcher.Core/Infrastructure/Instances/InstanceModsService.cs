using System.Globalization;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Instances;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Domain.Paths;
using Rdvex.Launcher.Core.Infrastructure.Http;

namespace Rdvex.Launcher.Core.Infrastructure.Instances;

/// <summary>
/// Mods de uma instancia em <c>.minecraft/mods/</c>.
///
/// <para>
/// Desabilitar e rename para <c>.jar.disabled</c>, nunca exclusao. O servico
/// nao le o conteudo do JAR (versao fica desconhecida) e recusa tocar em mod
/// declarado no <c>instance.json</c>: verify/repair restauram esse arquivo e a
/// acao da UI seria desfeita sem aviso.
/// </para>
/// <para>
/// Todo nome de arquivo e validado como nome simples e resolvido com
/// <see cref="PathRule.ResolveUnder"/>; nenhuma operacao escreve fora de
/// <c>mods/</c>.
/// </para>
/// </summary>
public sealed class InstanceModsService : IInstanceModsService
{
    /// <summary>Teto de download de um mod: 100 MB. Acima disso e erro de origem, nao um mod.</summary>
    public const long MaxDownloadBytes = 100L * 1024 * 1024;

    private const string ModsRelativePrefix = ".minecraft/mods/";
    private const string DisabledSuffix = ".disabled";
    private const string JarSuffix = ".jar";
    private const int MaxNameAttempts = 1_000;
    private const int CopyBufferSize = 81_920;

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

    private readonly InstanceStore _store;
    private readonly IFileSystem _fileSystem;
    private readonly HttpClient _httpClient;
    private readonly ILauncherLog _log;

    public InstanceModsService(
        InstanceStore store,
        IFileSystem fileSystem,
        HttpClient httpClient,
        ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(httpClient);

        _store = store;
        _fileSystem = fileSystem;
        _httpClient = httpClient;
        _log = log ?? NullLauncherLog.Instance;
    }

    public async Task<IReadOnlyList<InstanceMod>> ListAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var modsDirectory = GetModsDirectory(instanceId);
        if (!_fileSystem.DirectoryExists(modsDirectory))
        {
            return [];
        }

        var mods = new List<InstanceMod>();
        foreach (var path in _fileSystem.EnumerateFiles(modsDirectory, "*", recursive: false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName = Path.GetFileName(path);
            if (!TryDescribe(fileName, out var enabled))
            {
                continue;
            }

            mods.Add(new InstanceMod
            {
                FileName = fileName,
                Name = enabled ? fileName : fileName[..^DisabledSuffix.Length],
                Version = null,
                Enabled = enabled,
                IsManaged = IsManaged(manifest, fileName),
            });
        }

        return mods
            .OrderBy(static mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static mod => mod.FileName, StringComparer.Ordinal)
            .ToList();
    }

    public async Task ToggleAsync(
        string instanceId,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var modsDirectory = GetModsDirectory(instanceId);
        var (currentName, currentPath) = ResolveExistingMod(instanceId, modsDirectory, fileName);

        if (IsManaged(manifest, currentName))
        {
            throw Managed(instanceId, currentName);
        }

        var destinationName = GetCounterpart(currentName);
        var destinationPath = ResolveModPath(modsDirectory, destinationName);
        if (_fileSystem.FileExists(destinationPath))
        {
            throw new LauncherException(
                LauncherErrorCode.InvalidState,
                $"Nao e possivel alternar '{currentName}': '{destinationName}' ja existe.",
                new Dictionary<string, string>
                {
                    ["instanceId"] = instanceId,
                    ["fileName"] = currentName,
                    ["destination"] = destinationName,
                });
        }

        try
        {
            _fileSystem.MoveFile(currentPath, destinationPath, overwrite: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw LauncherException.From(exception, $"alternar mod '{currentName}'");
        }

        _log.Info("mods", $"Mod '{currentName}' da instancia '{instanceId}' virou '{destinationName}'.");
    }

    public async Task RemoveAsync(
        string instanceId,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var modsDirectory = GetModsDirectory(instanceId);
        var (currentName, currentPath) = ResolveExistingMod(instanceId, modsDirectory, fileName);

        if (IsManaged(manifest, currentName))
        {
            throw Managed(instanceId, currentName);
        }

        try
        {
            _fileSystem.DeleteFile(currentPath);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw LauncherException.From(exception, $"remover mod '{currentName}'");
        }

        _log.Info("mods", $"Mod '{currentName}' removido da instancia '{instanceId}'.");
    }

    public async Task<InstanceMod> AddFromFileAsync(
        string instanceId,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var source = GetExistingJar(sourcePath, "origem");
        var fileName = EnsureModFileName(Path.GetFileName(source));

        var modsDirectory = GetModsDirectory(instanceId);
        _fileSystem.CreateDirectory(modsDirectory);

        var targetName = FindUniqueName(modsDirectory, fileName);
        var targetPath = ResolveModPath(modsDirectory, targetName);

        try
        {
            _fileSystem.CopyFile(source, targetPath, overwrite: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            TryDelete(targetPath);
            throw LauncherException.From(exception, $"copiar mod '{fileName}'");
        }

        _log.Info("mods", $"Mod '{fileName}' copiado para a instancia '{instanceId}' como '{targetName}'.");
        return Describe(manifest, targetName);
    }

    public async Task<InstanceMod> AddFromUrlAsync(
        string instanceId,
        string url,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _store.GetRequiredAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var uri = ParseHttpUri(url);

        var modsDirectory = GetModsDirectory(instanceId);
        _fileSystem.CreateDirectory(modsDirectory);

        var tempPath = ResolveModPath(
            modsDirectory,
            ".download-" + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(DownloadTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", LauncherHttpClient.UserAgent);

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new LauncherException(
                    LauncherErrorCode.NetworkError,
                    $"Download do mod falhou com HTTP {(int)response.StatusCode}.",
                    new Dictionary<string, string>
                    {
                        ["host"] = uri.Host,
                        ["status"] = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture),
                    });
            }

            if (response.Content.Headers.ContentLength is > MaxDownloadBytes)
            {
                throw TooLarge(instanceId);
            }

            var fileName = ChooseFileName(response, uri);
            var targetName = FindUniqueName(modsDirectory, fileName);
            var targetPath = ResolveModPath(modsDirectory, targetName);

            var total = await DownloadToFileAsync(response, tempPath, instanceId, timeout.Token)
                .ConfigureAwait(false);
            if (total == 0)
            {
                throw new LauncherException(
                    LauncherErrorCode.ValidationError,
                    $"O download de '{fileName}' veio vazio.",
                    new Dictionary<string, string> { ["instanceId"] = instanceId });
            }

            _fileSystem.MoveFile(tempPath, targetPath, overwrite: false);

            _log.Info("mods", $"Mod '{fileName}' baixado para a instancia '{instanceId}' como '{targetName}'.");
            return Describe(manifest, targetName);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LauncherException(
                LauncherErrorCode.Timeout,
                "O download do mod demorou mais de 60 segundos.",
                new Dictionary<string, string> { ["instanceId"] = instanceId });
        }
        catch (LauncherException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw LauncherException.From(exception, "baixar mod");
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private async Task<long> DownloadToFileAsync(
        HttpResponseMessage response,
        string tempPath,
        string instanceId,
        CancellationToken cancellationToken)
    {
        await using var source = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var destination = _fileSystem.OpenCreate(tempPath);

        var buffer = new byte[CopyBufferSize];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxDownloadBytes)
            {
                throw TooLarge(instanceId);
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        _fileSystem.FlushToDisk(destination);
        return total;
    }

    /// <summary>
    /// Nome do Content-Disposition (preferindo a forma RFC 5987) ou o ultimo
    /// segmento da URL, sempre forcado a <c>.jar</c>. Qualquer separador vira
    /// parte do nome sanitizado, entao <c>../../evil.jar</c> nunca escapa.
    /// </summary>
    private static string ChooseFileName(HttpResponseMessage response, Uri requestUri)
    {
        var fromHeader = SanitizeJarName(GetDispositionFileName(response.Content));
        if (fromHeader is not null)
        {
            return fromHeader;
        }

        return SanitizeJarName(GetUrlFileName(requestUri)) ?? "mod.jar";
    }

    private static string? GetDispositionFileName(HttpContent content)
    {
        try
        {
            var disposition = content.Headers.ContentDisposition;
            return disposition?.FileNameStar ?? disposition?.FileName;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string GetUrlFileName(Uri uri)
    {
        var path = uri.AbsolutePath;
        var lastSlash = path.LastIndexOf('/');
        var name = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        return Uri.UnescapeDataString(name);
    }

    private static string? SanitizeJarName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var name = raw.Trim().Trim('"');
        var slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        name = name.Trim();
        if (name.Length == 0 || name is "." or "..")
        {
            return null;
        }

        if (name.EndsWith(JarSuffix + DisabledSuffix, StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^DisabledSuffix.Length];
        }

        if (!name.EndsWith(JarSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var dot = name.LastIndexOf('.');
            name = dot > 0 ? name[..dot] + JarSuffix : name + JarSuffix;
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        name = name
            .Replace(':', '_')
            .Replace('*', '_')
            .Replace('?', '_')
            .Replace('"', '_')
            .Replace('<', '_')
            .Replace('>', '_')
            .Replace('|', '_')
            .Trim();

        return name.Length == 0 || name == JarSuffix ? null : name;
    }

    private string FindUniqueName(string modsDirectory, string fileName)
    {
        if (IsNameAvailable(modsDirectory, fileName))
        {
            return fileName;
        }

        var extension = fileName[^JarSuffix.Length..];
        var stem = fileName[..^JarSuffix.Length];
        if (stem.Length == 0)
        {
            stem = "mod";
        }

        for (var suffix = 2; suffix <= MaxNameAttempts; suffix++)
        {
            var candidate = stem + "-" + suffix.ToString(CultureInfo.InvariantCulture) + extension;
            if (IsNameAvailable(modsDirectory, candidate))
            {
                return candidate;
            }
        }

        throw new LauncherException(
            LauncherErrorCode.InvalidState,
            $"Nao foi possivel gerar um nome unico para '{fileName}' em mods/.",
            new Dictionary<string, string> { ["fileName"] = fileName });
    }

    private bool IsNameAvailable(string modsDirectory, string fileName)
    {
        var path = ResolveModPath(modsDirectory, fileName);

        // O par habilitado/desabilitado conta como o mesmo mod: adicionar
        // 'x.jar' quando so existe 'x.jar.disabled' criaria um duplicado.
        return !_fileSystem.FileExists(path) && !_fileSystem.FileExists(path + DisabledSuffix);
    }

    private (string FileName, string Path) ResolveExistingMod(
        string instanceId,
        string modsDirectory,
        string requestedFileName)
    {
        var fileName = EnsureModFileName(requestedFileName);
        var path = ResolveModPath(modsDirectory, fileName);
        if (_fileSystem.FileExists(path))
        {
            return (fileName, path);
        }

        var counterpart = GetCounterpart(fileName);
        var counterpartPath = ResolveModPath(modsDirectory, counterpart);
        if (_fileSystem.FileExists(counterpartPath))
        {
            return (counterpart, counterpartPath);
        }

        throw new LauncherException(
            LauncherErrorCode.NotFound,
            $"Mod '{requestedFileName}' nao existe na instancia '{instanceId}'.",
            new Dictionary<string, string>
            {
                ["instanceId"] = instanceId,
                ["fileName"] = requestedFileName,
            });
    }

    private string GetExistingJar(string sourcePath, string role)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                $"O caminho de {role} do mod esta vazio.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(sourcePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                $"O caminho de {role} do mod e invalido: '{sourcePath}'.",
                new Dictionary<string, string> { ["path"] = sourcePath },
                exception);
        }

        if (!_fileSystem.FileExists(fullPath))
        {
            throw new LauncherException(
                LauncherErrorCode.FileMissing,
                $"O arquivo de {role} do mod nao existe: '{sourcePath}'.",
                new Dictionary<string, string> { ["path"] = sourcePath });
        }

        if (!fullPath.EndsWith(JarSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                $"O arquivo de {role} precisa ser .jar: '{sourcePath}'.",
                new Dictionary<string, string> { ["path"] = sourcePath });
        }

        return fullPath;
    }

    private static string EnsureModFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName is "." or ".." ||
            !string.Equals(fileName, fileName.Trim(), StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(':') ||
            fileName.Contains('\0') ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            throw InvalidName(fileName);
        }

        if (!fileName.EndsWith(JarSuffix, StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(JarSuffix + DisabledSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw InvalidName(fileName);
        }

        return fileName;
    }

    private static string GetCounterpart(string fileName) =>
        fileName.EndsWith(JarSuffix + DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^DisabledSuffix.Length]
            : fileName + DisabledSuffix;

    private static string ResolveModPath(string modsDirectory, string fileName)
    {
        try
        {
            return PathRule.ResolveUnder(modsDirectory, fileName);
        }
        catch (LauncherException exception) when (exception.Code == LauncherErrorCode.ManifestInvalid)
        {
            throw InvalidName(fileName, exception);
        }
    }

    private string GetModsDirectory(string instanceId) =>
        InstanceLayout.GetModsDirectory(_store.GetInstanceDirectory(instanceId));

    private static bool TryDescribe(string fileName, out bool enabled)
    {
        if (fileName.EndsWith(JarSuffix + DisabledSuffix, StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
            return true;
        }

        enabled = fileName.EndsWith(JarSuffix, StringComparison.OrdinalIgnoreCase);
        return enabled;
    }

    private static bool IsManaged(LauncherManifest manifest, string fileName)
    {
        var logicalName = fileName.EndsWith(JarSuffix + DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^DisabledSuffix.Length]
            : fileName;

        // Case-insensitive: no Windows o disco nao diferencia, e recusar demais
        // e melhor que apagar um arquivo que o manifest restaura.
        return manifest.Files.Any(file =>
            string.Equals(file.Path, ModsRelativePrefix + logicalName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(file.Path, ModsRelativePrefix + fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static InstanceMod Describe(LauncherManifest manifest, string fileName) =>
        new()
        {
            FileName = fileName,
            Name = fileName,
            Version = null,
            Enabled = true,
            IsManaged = IsManaged(manifest, fileName),
        };

    private static LauncherException Managed(string instanceId, string fileName) =>
        new(
            LauncherErrorCode.InvalidState,
            $"'{fileName}' e gerenciado pelo manifest da instancia e nao pode ser alterado pela UI.",
            new Dictionary<string, string>
            {
                ["instanceId"] = instanceId,
                ["fileName"] = fileName,
            });

    private static LauncherException InvalidName(string? fileName, Exception? inner = null) =>
        new(
            LauncherErrorCode.ValidationError,
            $"Nome de mod invalido: '{fileName}'.",
            new Dictionary<string, string> { ["fileName"] = fileName ?? string.Empty },
            inner);

    private static LauncherException TooLarge(string? instanceId) =>
        new(
            LauncherErrorCode.ValidationError,
            $"O mod excede o limite de {MaxDownloadBytes / (1024 * 1024)} MB.",
            new Dictionary<string, string>
            {
                ["instanceId"] = instanceId ?? string.Empty,
                ["maxBytes"] = MaxDownloadBytes.ToString(CultureInfo.InvariantCulture),
            });

    private static Uri ParseHttpUri(string url)
    {
        // A URL nao entra na mensagem/contexto: CDN assinada carrega token.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new LauncherException(
                LauncherErrorCode.ValidationError,
                "URL de mod invalida (use http ou https).");
        }

        return uri;
    }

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
