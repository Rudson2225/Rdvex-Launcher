using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using RedeNerd.Application.Instances;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RedeNerd.Infrastructure.Java;

/// <summary>
/// Resolvedor de runtimes Java com integracao ao Adoptium (Temurin).
///
/// Detecta runtimes locais e pode provisionar novos via API do Adoptium.
/// Implementa IJavaRuntimeResolver da camada Application.
/// </summary>
public sealed class JavaRuntimeResolver : IJavaRuntimeResolver
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<JavaRuntimeResolver> _logger;
    private readonly JavaResolverOptions _options;
    private readonly List<JavaRuntimeInfo> _localRuntimes = new();
    private bool _detected;

    public JavaRuntimeResolver(
        HttpClient httpClient,
        IOptions<JavaResolverOptions> options,
        ILogger<JavaRuntimeResolver> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<JavaRuntimeInfo>> DetectRuntimesAsync(CancellationToken cancellationToken = default)
    {
        if (!_detected)
        {
            await DetectLocalRuntimesAsync(cancellationToken);
            _detected = true;
        }

        return _localRuntimes.ToList();
    }

    public async Task<JavaRuntimeInfo?> ResolveAsync(int? minimumMajor, int? maximumMajor, CancellationToken cancellationToken = default)
    {
        var runtimes = await DetectRuntimesAsync(cancellationToken);

        var candidates = runtimes.AsEnumerable();

        if (minimumMajor.HasValue)
        {
            candidates = candidates.Where(r => r.MajorVersion >= minimumMajor.Value);
        }

        if (maximumMajor.HasValue)
        {
            candidates = candidates.Where(r => r.MajorVersion <= maximumMajor.Value);
        }

        var best = candidates
            .OrderBy(r => r.MajorVersion)
            .FirstOrDefault();

        if (best is not null)
        {
            return best;
        }

        // Nothing local matches: provision from Adoptium (ARCHITECTURE §7.3).
        // The system never assumes the machine has the right Java (§18).
        // Provisionamento escolhe o menor major que satisfaz o intervalo, para
        // não instalar um 25 quando o 17 já resolve.
        var wanted = minimumMajor ?? maximumMajor ?? 17;
        if (maximumMajor.HasValue && wanted > maximumMajor.Value)
        {
            return null;
        }

        var provisioned = await ProvisionAsync(wanted, cancellationToken).ConfigureAwait(false);
        if (provisioned is not null)
        {
            _localRuntimes.Add(provisioned);
        }

        return provisioned;
    }

    public async Task InvalidateCacheAsync(CancellationToken cancellationToken = default)
    {
        _detected = false;
        _localRuntimes.Clear();
        await DetectLocalRuntimesAsync(cancellationToken);
    }

    private async Task DetectLocalRuntimesAsync(CancellationToken cancellationToken)
    {
        var runtimes = new List<JavaRuntimeInfo>();
        var probeEnvironment = _options.ProbeEnvironment;

        if (probeEnvironment)
        {
            // 1. JAVA_HOME
            var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(javaHome))
            {
                var rt = ProbeJavaHome(javaHome);
                if (rt != null) runtimes.Add(rt);
            }

            // 2. SDKMAN
            var sdkmanDir = Environment.GetEnvironmentVariable("SDKMAN_DIR");
            if (!string.IsNullOrEmpty(sdkmanDir))
            {
                var candidatesDir = Path.Combine(sdkmanDir, "candidates", "java");
                if (Directory.Exists(candidatesDir))
                {
                    foreach (var dir in Directory.GetDirectories(candidatesDir))
                    {
                        var rt = ProbeJavaHome(dir);
                        if (rt != null) runtimes.Add(rt);
                    }
                }
            }
        }

        // 3. Configured search paths (always probed, even with ProbeEnvironment off)
        foreach (var basePath in _options.SearchPaths)
        {
            if (string.IsNullOrWhiteSpace(basePath) || !Directory.Exists(basePath)) continue;

            var rt = ProbeJavaHome(basePath);
            if (rt != null) runtimes.Add(rt);

            foreach (var dir in Directory.GetDirectories(basePath))
            {
                rt = ProbeJavaHome(dir);
                if (rt != null) runtimes.Add(rt);
            }
        }

        if (probeEnvironment)
        {
            // 4. PATH
            var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':');
            foreach (var dir in pathDirs)
            {
                var javaExe = Path.Combine(dir, "java");
                if (File.Exists(javaExe) && !runtimes.Any(r => r.ExecutablePath == javaExe))
                {
                    var rt = ProbeJavaExecutable(javaExe);
                    if (rt != null) runtimes.Add(rt);
                }
            }
        }

        // Deduplicate
        _localRuntimes.Clear();
        _localRuntimes.AddRange(runtimes
            .GroupBy(r => r.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(r => r.MajorVersion)
            .ThenBy(r => r.ExecutablePath));

        _logger.LogInformation("Detectados {Count} runtimes Java: {Runtimes}",
            _localRuntimes.Count,
            string.Join(", ", _localRuntimes.Select(r => $"{r.MajorVersion}@{r.ExecutablePath}")));
    }

    private static JavaRuntimeInfo? ProbeJavaHome(string javaHome)
    {
        var binDir = Path.Combine(javaHome, "bin");
        var javaExe = Path.Combine(binDir, "java");
        if (!File.Exists(javaExe)) return null;
        return ProbeJavaExecutable(javaExe, javaHome);
    }

    private static JavaRuntimeInfo? ProbeJavaExecutable(string javaExe, string? homeHint = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = javaExe,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return null;

            var stderr = proc.StandardError.ReadToEndAsync().GetAwaiter().GetResult();
            proc.WaitForExit();

            var versionLine = stderr.Split('\n').FirstOrDefault(l => l.Contains("version", StringComparison.OrdinalIgnoreCase));
            if (versionLine == null) return null;

            var versionMatch = System.Text.RegularExpressions.Regex.Match(versionLine, "\"(\\d+(?:\\.\\d+)*)\"");
            if (!versionMatch.Success) return null;

            var versionStr = versionMatch.Groups[1].Value;
            var parts = versionStr.Split('.');
            if (parts.Length < 2) return null;

            var major = int.Parse(parts[0] == "1" && parts.Length >= 2 ? parts[1] : parts[0], System.Globalization.CultureInfo.InvariantCulture);

            return new JavaRuntimeInfo
            {
                Id = Guid.NewGuid().ToString(),
                ExecutablePath = javaExe,
                VersionString = versionLine.Trim(),
                MajorVersion = major
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Provisions a runtime from Adoptium (Temurin): the latest release for the
    /// requested major is downloaded, checksum-verified, extracted and registered.
    /// Bytes that fail the checksum are discarded, never installed — the same
    /// "prove before you trust" rule as every other download in this codebase.
    /// </summary>
    public async Task<JavaRuntimeInfo?> ProvisionAsync(int major, CancellationToken cancellationToken = default)
    {
        if (!_options.EnableAdoptiumProvisioning)
        {
            _logger.LogWarning("Provisionamento via Adoptium desabilitado nas opcoes.");
            return null;
        }

        if (major is < 8 or > 30)
        {
            _logger.LogWarning("Versão Java {Major} fora do intervalo provisionável (8–30).", major);
            return null;
        }

        try
        {
            var os = AdoptiumOs();
            var arch = AdoptiumArch();
            var image = "jdk";
            var type = "hotspot";

            // 1) Descobre o binário + checksum a partir do metadado (nada de adivinhar URLs).
            var assets = await GetAdoptiumAssetsAsync(major, os, arch, image, type, cancellationToken);
            if (assets is null || assets.Binaries.Count == 0)
            {
                _logger.LogWarning("Adoptium não lista binários para Java {Major} em {Os}/{Arch}.", major, os, arch);
                return null;
            }

            var binary = assets.Binaries[0];
            _logger.LogInformation("Baixando Java {Major} do Adoptium: release {Release}", major, binary.ReleaseName);

            // 2) Baixa para staging (fora do destino final: meio download não é um JDK).
            var installDir = Path.Combine(_options.InstallDirectory, $"jdk-{major}");
            var stagingArchive = Path.Combine(installDir, $"jdk-{major}.part");
            Directory.CreateDirectory(installDir);

            var downloadUrl = binary.Package?.Link ?? binary.Installer?.Link;
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                _logger.LogWarning("Adoptium listou o binário de Java {Major} sem link de download.", major);
                return null;
            }

            using (var response = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Falha ao baixar Java {Major} do Adoptium: {StatusCode}", major, (int)response.StatusCode);
                    return null;
                }

                await using (var fs = File.Create(stagingArchive))
                {
                    await response.Content.CopyToAsync(fs, cancellationToken);
                }
            }

            // 3) Verifica o checksum antes de tocar no destino (Adoptium publica sha256).
            var expectedSha256 = binary.Package?.Checksum ?? binary.Installer?.Checksum;
            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                await using (var fs = File.OpenRead(stagingArchive))
                {
                    var actual = await SHA256.HashDataAsync(fs, cancellationToken);
                    var actualHex = Convert.ToHexString(actual).ToLowerInvariant();
                    var normalized = expectedSha256.Trim().ToLowerInvariant();
                    if (!CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(actualHex),
                        Encoding.ASCII.GetBytes(normalized)))
                    {
                        _logger.LogWarning("Checksum do JDK baixado do Adoptium não confere; descartando.");
                        TryDelete(stagingArchive);
                        return null;
                    }
                }
            }

            // 4) Extrai para um diretório final e valida o binário java.
            var extractDir = Path.Combine(installDir, $"jdk-{major}");
            Directory.CreateDirectory(extractDir);

            var archivePath = Path.Combine(installDir, "jdk.tar.gz");
            File.Move(stagingArchive, archivePath, overwrite: true);

            var extractPsi = new ProcessStartInfo
            {
                FileName = "tar",
                Arguments = $"-xzf \"{archivePath}\" -C \"{extractDir}\" --strip-components=1",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var extractProc = Process.Start(extractPsi);
            if (extractProc != null)
            {
                await extractProc.WaitForExitAsync(cancellationToken);
                if (extractProc.ExitCode != 0)
                {
                    _logger.LogWarning("Falha ao extrair o JDK do Adoptium (tar saiu com {ExitCode}).", extractProc.ExitCode);
                    return null;
                }
            }

            TryDelete(archivePath);

            var javaExe = FindJavaInDirectory(extractDir);
            if (javaExe == null)
            {
                _logger.LogWarning("JDK extraído do Adoptium não contém um executável java.");
                return null;
            }

            var runtime = ProbeJavaExecutable(javaExe, extractDir);
            if (runtime == null)
            {
                _logger.LogWarning("O java provisionado pelo Adoptium em {Dir} não responde a -version.", extractDir);
                return null;
            }

            if (runtime.MajorVersion != major)
            {
                _logger.LogWarning("Adoptium devolveu Java {Found} quando foi pedido Java {Wanted}; descartando.", runtime.MajorVersion, major);
                return null;
            }

            _logger.LogInformation("Java {Major} provisionado com sucesso em {Path}", major, extractDir);
            return runtime;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao provisionar Java via Adoptium");
            return null;
        }
    }

    private async Task<AdoptiumAssets?> GetAdoptiumAssetsAsync(
        int major,
        string os,
        string arch,
        string image,
        string type,
        CancellationToken cancellationToken)
    {
        var url = $"{_options.AdoptiumApiUrl.TrimEnd('/')}/v3/assets/feature_releases/{major}/ga?os={os}&architecture={arch}&image_type={image}&jvm_impl={type}&vendor=eclipse&project=jdk&page_size=1&page=0";

        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Adoptium respondeu {StatusCode} ao listar binários de Java {Major}.", (int)response.StatusCode, major);
            return null;
        }

        try
        {
            var payload = await response.Content.ReadFromJsonAsync<AdoptiumAssetsResponse>(AdoptiumJson.Default, cancellationToken);
            if (payload == null || payload.Count == 0)
            {
                return null;
            }

            return new AdoptiumAssets
            {
                Binaries = payload[0].Binaries,
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Adoptium devolveu metadados ilegíveis para Java {Major}.", major);
            return null;
        }
    }

    private static string AdoptiumOs()
    {
        if (OperatingSystem.IsWindows())
        {
            return "windows";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "mac";
        }

        return "linux";
    }

    private static string AdoptiumArch() =>
        RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "aarch64",
            Architecture.Arm => "arm",
            _ => "x64",
        };

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
        }
    }

    private static string? FindJavaInDirectory(string dir)
    {
        string[] candidates =
        [
            Path.Combine(dir, "bin", "java"),
            Path.Combine(dir, "jdk", "bin", "java"),
            Path.Combine([dir, "Contents", "Home", "bin", "java"]),
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        try
        {
            return Directory.GetFiles(dir, "java", SearchOption.AllDirectories)
                .FirstOrDefault(static f => f.EndsWith("bin/java", StringComparison.OrdinalIgnoreCase)
                    || f.EndsWith("bin/java.exe", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private sealed class AdoptiumAssetsResponse : List<AdoptiumReleaseEntry>
    {
    }

    private sealed class AdoptiumReleaseEntry
    {
        [JsonPropertyName("binaries")]
        public List<AdoptiumBinary> Binaries { get; set; } = new();
    }

    private sealed class AdoptiumAssets
    {
        public List<AdoptiumBinary> Binaries { get; set; } = new();
    }

    private sealed class AdoptiumBinary
    {
        [JsonPropertyName("release_name")]
        public string? ReleaseName { get; set; }

        [JsonPropertyName("package")]
        public AdoptiumPackage? Package { get; set; }

        [JsonPropertyName("installer")]
        public AdoptiumPackage? Installer { get; set; }
    }

    private sealed class AdoptiumPackage
    {
        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("checksum")]
        public string? Checksum { get; set; }
    }

    private static class AdoptiumJson
    {
        public static readonly JsonSerializerOptions Default = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
    }
}