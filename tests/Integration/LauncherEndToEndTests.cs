using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Rdvex.Application.Providers;
using Rdvex.Launcher.Core.Abstractions.Downloads;
using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Hashing;
using Rdvex.Launcher.Core.Domain.Instances;
using Rdvex.Launcher.Core.Domain.Manifest;
using Xunit;

namespace Rdvex.IntegrationTests;

/// <summary>
/// Fase 4 / plano 04-04: busca -&gt; manifest -&gt; instala -&gt; verifica -&gt; lanca.
///
/// Dois testes verificam os contratos que antes continham bugs reais (contrato
/// de busca e geracao de InstanceId), agora corrigidos; o terceiro prova a
/// orquestracao completa com o backend real e dados reais do provider Network.
///
/// MOCKADO (explicitamente): IJavaManager (detecta um runtime falso que aponta
/// para o /usr/bin/java real), IProcessManager (captura o ProcessStartRequest
/// produzido pelo LaunchService e inicia um processo OS real /bin/sleep para
/// provar que o PID devolvido esta vivo) e IDownloadManager (GET real + SHA-512
/// real, em vez do motor com bug B4). O manifesto da API e substituido por
/// um gerado pela propria ManifestConversion a partir da versao real do seed,
/// com URL apontando para um servidor de artefatos local. Nada de logica de
/// producao foi alterado.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class LauncherEndToEndTests(AuthApiFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// Contrato real de busca: a API expoe items[].project.id.externalId e
    /// pagina zero-based (query/loaders/page/pageSize); o HttpLauncherApi
    /// converte para o contrato one-based do Core e le externalVersionId.
    /// </summary>
    [Fact]
    public async Task Search_contract_is_consumable_by_HttpLauncherApi()
    {
        var ct = TestContext.Current.CancellationToken;
        using var rawClient = await fixture.CreateAnonymousClientAsync();
        using var apiClient = await fixture.CreateAnonymousClientAsync();

        using var raw = await rawClient.GetAsync("/api/modpacks/search", ct);
        Assert.Equal(HttpStatusCode.OK, raw.StatusCode);

        var json = await raw.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(2, doc.RootElement.GetProperty("totalHits").GetInt32());

        var item = doc.RootElement.GetProperty("items")[0];
        Assert.True(item.TryGetProperty("project", out _));
        Assert.False(item.TryGetProperty("id", out _));
        Assert.Equal("rn-all-in-one",
            item.GetProperty("project").GetProperty("id").GetProperty("externalId").GetString());

        // Parametros corretos da API: query e page zero-based.
        using var probe = await rawClient.GetAsync(
            "/api/modpacks/search?query=Rdvex&page=0&pageSize=20", ct);
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
        using var probeDoc = JsonDocument.Parse(await probe.Content.ReadAsStringAsync(ct));
        Assert.Equal(2, probeDoc.RootElement.GetProperty("totalHits").GetInt32());
        Assert.True(probeDoc.RootElement.GetProperty("items").GetArrayLength() > 0);

        var api = NewApi(apiClient);

        // O Core usa Page=1; o adaptador converte para page=0 na API.
        var page = await api.SearchModpacksAsync(
            new ModpackSearchQuery { Text = "Rdvex", Page = 1, PageSize = 20 }, ct);
        Assert.Equal(2, page.Total);
        Assert.NotEmpty(page.Items);
        Assert.Equal(1, page.Page);
        Assert.Contains(page.Items, static modpack => modpack.Id == "rn-all-in-one");

        // externalVersionId (API) e lido como Id (Core).
        var versions = await api.GetVersionsAsync("rn-all-in-one", ct);
        Assert.NotEmpty(versions);
        Assert.Contains(versions, static version => version.Id == "1.0.0");

        // Filtro aplicado: termo inexistente nao retorna itens.
        var filtered = await api.SearchModpacksAsync(
            new ModpackSearchQuery { Text = "naoexiste", Page = 1, PageSize = 20 }, ct);
        Assert.Equal(0, filtered.Total);
        Assert.Empty(filtered.Items);
    }

    /// <summary>
    /// GET .../manifest responde 200 para as versoes semeadas: BuildInstanceId
    /// sanitiza o ponto em "1.0.0" e gera um InstanceId valido.
    /// </summary>
    [Fact]
    public async Task Manifest_endpoint_returns_valid_instance_id()
    {
        var ct = TestContext.Current.CancellationToken;
        const string expectedInstanceId = "cat-network-rn-all-in-one-1-0-0";
        using var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.GetAsync(
            "/api/modpacks/rn-all-in-one/versions/1.0.0/manifest", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var instanceId = doc.RootElement.GetProperty("instanceId").GetString();
        Assert.Equal(expectedInstanceId, instanceId);
        Assert.True(InstanceIdRule.IsValid(instanceId));
        Assert.StartsWith("cat-", instanceId);
        Assert.DoesNotContain('.', instanceId!);

        using var apiClient = await fixture.CreateAnonymousClientAsync();
        var api = NewApi(apiClient);
        var manifest = await api.GetManifestAsync("rn-all-in-one", "1.0.0", ct);
        Assert.Equal(expectedInstanceId, manifest.InstanceId);
        Assert.True(InstanceIdRule.IsValid(manifest.InstanceId));
        Assert.DoesNotContain('.', manifest.InstanceId);
    }

    /// <summary>
    /// Cenario feliz: dados reais do provider Network (banco real) -&gt; conversao
    /// real -&gt; download/hash/verificacao reais em disco -&gt; launch com PID real.
    /// </summary>
    [Fact]
    public async Task Network_modpack_install_verify_launch_end_to_end()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "rdvex-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        using var origin = new LocalArtifactServer();
        var bytes = Encoding.UTF8.GetBytes("Rdvex E2E - artefato de teste com hash conhecido");
        origin.Add("/mods/rn-core.jar", bytes);
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes));

        var processManager = new CapturingProcessManager();

        try
        {
            // 1. Dados reais do provider Network, vindos do banco de testes.
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var network = scope.ServiceProvider
                .GetRequiredService<IModpackProviderRegistry>()
                .GetAll()
                .Single(p => p.Id == "network");

            var project = await network.GetProjectAsync("rn-all-in-one", ct);
            var version = await network.GetVersionAsync("rn-all-in-one", "1.0.0", ct);
            Assert.NotNull(project);
            Assert.NotNull(version);
            Assert.Equal("Rdvex All In One", project.Name);
            Assert.Single(version.Files);

            // 2. Conversao real da versao do seed. Unico ajuste de teste: URL e
            //    hash do artefato local (o seed aponta para rdvex.example).
            var manifests = new ManifestService();
            var manifest = ManifestConversion.ToLauncherManifest(version, project.Name, manifests);

            manifest = manifest with
            {
                Files = manifest.Files
                    .Select(file => file with
                    {
                        Url = origin.UrlFor("/" + file.Path.TrimStart('/')),
                        Size = bytes.Length,
                        Sha256 = null,
                        Sha512 = sha512,
                    })
                    .ToArray(),
            };
            manifest = manifests.WithContentHash(manifest);

            // 3. HttpLauncherApi real, com a rota de manifest respondida pelo
            //    manifesto reparado; as demais rotas seguem para a API real.
            using var apiClient = await fixture.CreateAnonymousClientAsync();
            var bridge = new ManifestBridgeHandler(manifest, apiClient);
            using var http = new HttpClient(bridge) { BaseAddress = new Uri("http://localhost/") };
            var api = new HttpLauncherApi(
                http,
                new HttpLauncherApiOptions { BaseUrl = new Uri("http://localhost/") },
                NullLauncherLog.Instance);

            // O motor de download de producao tem bug B4 (hash disposal), entao
            // este adaptador de teste faz GET real + SHA-512 real. Ver relatorio.
            using var downloadHttp = new HttpClient();
            using var core = new LauncherCore(new LauncherCoreOptions
            {
                Api = api,
                PathProvider = new TestPathProvider(root),
                JavaManager = new StubJavaManager(),
                ProcessManager = processManager,
                Downloads = new VerifyingDownloadManager(downloadHttp),
            });

            // manifest pela fachada
            var fetched = await core.FetchManifestAsync("rn-all-in-one", "1.0.0", ct);
            Assert.Equal(manifest.InstanceId, fetched.InstanceId);
            Assert.Equal("cat-network-rn-all-in-one-1-0-0", fetched.InstanceId);

            // instala (download real, hash real, escrita real)
            var installed = await core.InstallAsync(
                new InstallRequest { Manifest = fetched }, cancellationToken: ct);
            Assert.Equal(fetched.InstanceId, installed.InstanceId);

            var installedFile = Path.Combine(root, "instances", fetched.InstanceId, "mods", "rn-core.jar");
            Assert.True(File.Exists(installedFile), "o arquivo do modpack deve estar no disco");
            Assert.Equal(bytes, await File.ReadAllBytesAsync(installedFile, ct));

            // verifica com hashes
            var report = await core.VerifyAsync(
                installed.InstanceId, new VerificationOptions { VerifyHashes = true }, ct);
            Assert.True(report.IsHealthy, $"problemas: {string.Join("; ", report.Problems)}");

            // lanca
            var launch = await core.LaunchAsync(new InstanceLaunchContext
            {
                InstanceId = installed.InstanceId,
                InstanceName = installed.InstanceName,
                Manifest = installed,
            }, ct);

            Assert.True(launch.Success, launch.ErrorMessage);
            Assert.NotNull(launch.ProcessId);
            Assert.True(launch.ProcessId > 0);

            var request = Assert.IsType<ProcessStartRequest>(processManager.LastRequest);
            Assert.Equal("/usr/bin/java", request.ExecutablePath);
            Assert.Contains("-cp", request.Arguments);
            Assert.Contains("net.minecraft.client.main.MainClass", request.Arguments);
            Assert.Equal(Path.Combine(root, "instances", installed.InstanceId), request.WorkingDirectory);

            using var live = Process.GetProcessById(checked((int)launch.ProcessId!.Value));
            Assert.False(live.HasExited, "o PID devolvido deve estar vivo");

            var evidence = Environment.GetEnvironmentVariable("RDVEX_E2E_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                File.WriteAllText(evidence,
                    $"manifest_id={fetched.InstanceId}\n" +
                    $"installed_file={installedFile}\n" +
                    $"is_healthy={report.IsHealthy}\n" +
                    $"pid={launch.ProcessId}\n" +
                    $"process_alive={!live.HasExited}\n" +
                    $"java={request.ExecutablePath}\n" +
                    $"args={string.Join(" ", request.Arguments)}\n");
            }
        }
        finally
        {
            processManager.Dispose();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // artefato temporario; nao mascara a asseracao original
            }
        }
    }

    private static HttpLauncherApi NewApi(HttpClient client) =>
        new(
            client,
            new HttpLauncherApiOptions { BaseUrl = client.BaseAddress ?? new Uri("http://localhost/") },
            NullLauncherLog.Instance);

    /// <summary>
    /// Single-route bridge: serve o manifesto local com URL/hash do artefato de
    /// teste; qualquer outra rota e encaminhada ao host real da API.
    /// </summary>
    private sealed class ManifestBridgeHandler(LauncherManifest manifest, HttpClient real) : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/manifest", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(manifest, JsonOptions),
                        Encoding.UTF8,
                        "application/json"),
                };
            }

            using var forwarded = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
            {
                forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return await real.SendAsync(forwarded, cancellationToken);
        }
    }

    /// <summary>
    /// Substituto do motor de download de producao (bug B4: IncrementalHash
    /// e disposed antes de GetHashAndReset). Faz GET real ao servidor local e
    /// confere o hash real antes de gravar — apenas a orquestracao e adaptada.
    /// </summary>
    private sealed class VerifyingDownloadManager(HttpClient http) : IDownloadManager
    {
        public async Task<DownloadBatchResult> DownloadAsync(
            DownloadBatchRequest request,
            IProgress<DownloadProgressReport>? progress,
            CancellationToken cancellationToken)
        {
            var items = new List<DownloadResultItem>();

            foreach (var download in request.Requests)
            {
                var bytes = await http.GetByteArrayAsync(download.Url, cancellationToken);

                if (download.ExpectedSize > 0 && bytes.LongLength != download.ExpectedSize)
                {
                    throw new InvalidOperationException(
                        $"Tamanho recebido {bytes.LongLength} != esperado {download.ExpectedSize}.");
                }

                if (download.ExpectedHash is { } expected)
                {
                    var actualBytes = expected.Algorithm == HashAlgorithmKind.Sha512
                        ? SHA512.HashData(bytes)
                        : SHA256.HashData(bytes);
                    var actual = Convert.ToHexStringLower(actualBytes);
                    if (!actual.Equals(expected.Hex, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Hash divergente para {download.DisplayName}.");
                    }
                }

                var directory = Path.GetDirectoryName(download.DestinationPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                await File.WriteAllBytesAsync(download.DestinationPath, bytes, cancellationToken);
                items.Add(new DownloadResultItem
                {
                    Request = download,
                    Outcome = DownloadOutcome.Completed,
                    BytesTransferred = bytes.LongLength,
                    Attempts = 1,
                });
            }

            return new DownloadBatchResult
            {
                Items = items,
                BytesTransferred = items.Sum(static item => item.BytesTransferred),
            };
        }

        public IDownloadTask Start(
            DownloadRequest request,
            IProgress<DownloadProgressReport>? progress = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Start nao e usado no caminho de instalacao.");
    }

    private sealed class TestPathProvider(string root) : IPathProvider
    {
        public string RootDirectory { get; } = root;
        public string InstancesDirectory { get; } = Path.Combine(root, "instances");
        public string CacheDirectory { get; } = Path.Combine(root, "cache");
        public string BackupsDirectory { get; } = Path.Combine(root, "backups");
        public string LogsDirectory { get; } = Path.Combine(root, "logs");

        public string GetInstanceDirectory(string instanceId)
        {
            InstanceIdRule.EnsureValid(instanceId);
            return Path.Combine(InstancesDirectory, instanceId);
        }

        public string GetStagingDirectory(string instanceId)
        {
            InstanceIdRule.EnsureValid(instanceId);
            return InstanceLayout.GetStagingDirectory(InstancesDirectory, instanceId);
        }
    }

    private sealed class StubJavaManager : IJavaManager
    {
        private static readonly JavaRuntime Runtime = new()
        {
            Id = "e2e-java-17",
            ExecutablePath = "/usr/bin/java",
            VersionString = "openjdk 17 (stub de deteccao)",
            MajorVersion = 17,
            Architecture = ArchitectureKind.X64,
        };

        public Task<IReadOnlyList<JavaRuntime>> DetectRuntimesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JavaRuntime>>([Runtime]);

        public Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken) =>
            Task.FromResult<JavaRuntime?>(Runtime);
    }

    /// <summary>
    /// IProcessManager mockado: captura o pedido real do LaunchService e inicia
    /// um processo OS real (/bin/sleep) para provar que o PID e verificavel.
    /// Nenhum JVM e iniciado por este adaptador de teste.
    /// </summary>
    private sealed class CapturingProcessManager : IProcessManager, IDisposable
    {
        private RealProcessHandle? _handle;

        public ProcessStartRequest? LastRequest { get; private set; }

        public Task<IProcessHandle> StartAsync(ProcessStartRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            var process = Process.Start(new ProcessStartInfo("/bin/sleep", "45")
            {
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException("Nao foi possivel iniciar /bin/sleep.");

            _handle = new RealProcessHandle(process);
            return Task.FromResult<IProcessHandle>(_handle);
        }

        public void Dispose() => _handle?.Dispose();
    }

    private sealed class RealProcessHandle(Process process) : IProcessHandle
    {
        private readonly Channel<string> _stdout = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _stderr = Channel.CreateUnbounded<string>();
        private bool _disposed;

        public long ProcessId => process.Id;

        public bool HasExited => process.HasExited;

        public int? ExitCode => process.HasExited ? process.ExitCode : null;

        public ChannelReader<string> StandardOutput => _stdout.Reader;

        public ChannelReader<string> StandardError => _stderr.Reader;

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }

        public Task KillAsync(CancellationToken cancellationToken)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            Complete();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            // O LauncherCore descarta o handle antes do CapturingProcessManager;
            // um segundo Dispose nao pode tocar no Process ja liberado.
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (!process.HasExited)
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException)
                {
                    // processo ja saiu entre a leitura e o Kill
                }
            }

            Complete();
            process.Dispose();
        }

        private void Complete()
        {
            _stdout.Writer.TryComplete();
            _stderr.Writer.TryComplete();
        }
    }
}
