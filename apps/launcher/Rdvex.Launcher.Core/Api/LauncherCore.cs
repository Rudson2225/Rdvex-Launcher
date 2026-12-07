using Rdvex.Launcher.Core.Abstractions;
using Rdvex.Launcher.Core.Abstractions.Accounts;
using Rdvex.Launcher.Core.Abstractions.Api;
using Rdvex.Launcher.Core.Application.Instances;
using Rdvex.Launcher.Core.Application.Java;
using Rdvex.Launcher.Core.Application.Manifests;
using Rdvex.Launcher.Core.Domain.Errors;
using Rdvex.Launcher.Core.Domain.Events;
using Rdvex.Launcher.Core.Domain.Manifest;
using Rdvex.Launcher.Core.Infrastructure.Downloads;
using Rdvex.Launcher.Core.Infrastructure.Events;
using Rdvex.Launcher.Core.Infrastructure.FileSystem;
using Rdvex.Launcher.Core.Infrastructure.Hashing;
using Rdvex.Launcher.Core.Infrastructure.Logging;
using Rdvex.Launcher.Core.Infrastructure.Paths;

namespace Rdvex.Launcher.Core.Api;

/// <summary>
/// Fachada do Core: uma unica porta de entrada para quem nao quer armar a
/// camada de aplicacao na mao (bindings de Electron, Tauri, console de
/// diagnostico, testes).
///
/// <para>
/// A fachada nao esconde nada: cada metodo delega para o servico que faz o
/// trabalho real (<see cref="InstanceInstaller"/>,
/// <see cref="InstanceUpdater"/>, <see cref="InstanceRepairer"/>,
/// <see cref="InstanceVerifier"/>, <see cref="JavaRuntimeSelector"/>). Quem
/// precisar de controle fino continua podendo compor os servicos direto.
/// </para>
/// <para>
/// Sem UI, sem plataforma: tudo que difere entre Windows, Android e Linux chega
/// opcional via <see cref="LauncherCoreOptions"/>. Adaptor ausente vira
/// <see cref="LauncherErrorCode.PlatformUnsupported"/>, nunca silencio.
/// </para>
/// </summary>
public sealed class LauncherCore : IDisposable
{
    private readonly ILauncherLog _log;
    private readonly InstanceStore _store;
    private readonly InstanceLifecycleService _lifecycle;
    private readonly InstanceVerifier _verifier;
    private readonly InstanceInstaller _installer;
    private readonly InstanceUpdater _updater;
    private readonly InstanceRepairer _repairer;
    private readonly IJavaManager? _javaManager;
    private readonly JavaRuntimeSelector? _javaSelector;
    private readonly IAccountManager? _accountManager;
    private readonly IProcessManager? _processManager;
    private readonly LaunchService? _launchService;
    private readonly HttpClient? _ownedHttpClient;
    private readonly IDownloadManager _downloads;

    public LauncherCore(LauncherCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Redacao e obrigatoria no caminho de saida: um host pode ligar um log
        // que joga em arquivo plano, e segredo nao pode chegar la.
        _log = new RedactingLauncherLog(options.Log ?? NullLauncherLog.Instance);

        Paths = options.PathProvider ?? CreateDefaultPaths(options);
        Events = options.EventBus ?? new LauncherEventBus(_log);

        IFileSystem fileSystem = options.FileSystem ?? new SystemFileSystem();
        var hashVerifier = options.HashVerifier ?? new StreamingHashVerifier(fileSystem);
        var manifests = new ManifestService();

        _store = new InstanceStore(Paths, fileSystem, manifests, _log);
        _verifier = new InstanceVerifier(_store, fileSystem, hashVerifier, Events, _log);

        // Um unico motor de download para instalar, atualizar e reparar: o mesmo
        // cache, a mesma concorrencia, a mesma conta de progresso.
        _downloads = options.Downloads!;
        if (options.Downloads is null)
        {
            if (options.HttpClient is null)
            {
                _ownedHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            }

            var cache = options.DownloadCache ?? new ContentAddressedDownloadCache(
                Path.Combine(Paths.CacheDirectory, "objects"),
                fileSystem,
                hashVerifier,
                _log);

            _downloads = new HttpDownloadManager(
                options.HttpClient ?? _ownedHttpClient!,
                fileSystem,
                hashVerifier,
                cache,
                options.DownloadOptions,
                _log);
        }

        _installer = new InstanceInstaller(Paths, fileSystem, _downloads, hashVerifier, _store, manifests, Events, _log);
        _updater = new InstanceUpdater(fileSystem, _downloads, hashVerifier, _store, manifests, Events, _log);
        _repairer = new InstanceRepairer(fileSystem, _downloads, hashVerifier, _store, _verifier, Events, _log);

        Api = options.Api;
        _javaManager = options.JavaManager;
        _javaSelector = options.JavaManager is null ? null : new JavaRuntimeSelector(options.JavaManager, _log);
        _accountManager = options.AccountManager;
        _processManager = options.ProcessManager;

        _launchService = (_javaSelector != null && _processManager != null)
            ? new LaunchService(Paths, fileSystem, _javaSelector, _processManager, _log)
            : null;

        _lifecycle = new InstanceLifecycleService(_store, fileSystem, _launchService, _log);
    }

    /// <summary>Eventos do Core. Assinar aqui e o caminho da UI para progresso e erro.</summary>
    public ILauncherEventBus Events { get; }

    public IPathProvider Paths { get; }

    /// <summary>Contrato com o backend. Nulo enquanto o host nao registrar um adapter.</summary>
    public ILauncherApi? Api { get; }

    // ---------------------------------------------------------------- instancias

    public Task<IReadOnlyList<LauncherManifest>> ListInstancesAsync(CancellationToken cancellationToken = default) =>
        _store.ListAsync(cancellationToken);

    public Task<LauncherManifest?> FindInstanceAsync(string instanceId, CancellationToken cancellationToken = default) =>
        _store.FindAsync(instanceId, cancellationToken);

    public Task<LauncherManifest> InstallAsync(
        InstallRequest request,
        IProgress<InstallProgressEvent>? progress = null,
        CancellationToken cancellationToken = default) =>
        _installer.InstallAsync(request, progress, cancellationToken);

    public Task<LauncherManifest> UpdateAsync(
        string instanceId,
        LauncherManifest newManifest,
        IProgress<UpdateProgressEvent>? progress = null,
        CancellationToken cancellationToken = default) =>
        _updater.UpdateAsync(instanceId, newManifest, progress, cancellationToken);

    public Task<RepairResult> RepairAsync(
        string instanceId,
        IProgress<RepairProgressEvent>? progress = null,
        CancellationToken cancellationToken = default) =>
        _repairer.RepairAsync(instanceId, progress, cancellationToken);

    /// <summary>Somente leitura: relatorio do disco, sem mexer em nada.</summary>
    public Task<InstanceVerificationReport> VerifyAsync(
        string instanceId,
        VerificationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _verifier.VerifyAsync(instanceId, options, cancellationToken);

    /// <summary>Copia a instancia com novo ID/nome; <paramref name="newName"/> nulo vira "&lt;nome&gt; (cópia)".</summary>
    public Task<LauncherManifest> DuplicateInstanceAsync(
        string instanceId,
        string? newName = null,
        CancellationToken cancellationToken = default) =>
        _lifecycle.DuplicateAsync(instanceId, newName, cancellationToken);

    /// <summary>Troca so o nome exibido; ID e pasta continuam os mesmos.</summary>
    public Task<LauncherManifest> RenameInstanceAsync(
        string instanceId,
        string newName,
        CancellationToken cancellationToken = default) =>
        _lifecycle.RenameAsync(instanceId, newName, cancellationToken);

    /// <summary>Remove a instancia; recusa se estiver rodando e e idempotente se ja nao existe.</summary>
    public Task DeleteInstanceAsync(string instanceId, CancellationToken cancellationToken = default) =>
        _lifecycle.DeleteAsync(instanceId, cancellationToken);

    // ---------------------------------------------------------------- launch

    public Task<InstanceLaunchResult> LaunchAsync(InstanceLaunchContext context, CancellationToken cancellationToken = default)
    {
        if (_launchService is null)
            throw NotRegistered("launch");
        context.Validate();
        return _launchService.LaunchAsync(context, cancellationToken);
    }

    public Task<InstanceLaunchResult> LaunchAsync(string instanceId, InstanceLaunchContext context, CancellationToken cancellationToken = default)
    {
        if (_launchService is null)
            throw NotRegistered("launch");
        if (context.InstanceId != instanceId)
        {
            context = context with { InstanceId = instanceId };
        }
        context.Validate();
        return _launchService.LaunchAsync(context, cancellationToken);
    }

    /// <summary>
    /// Estado de execucao de cada instancia instalada, na mesma ordem de
    /// <see cref="ListInstancesAsync"/>. Lock de PID morto/corrompido e limpo
    /// pela reconciliacao no caminho.
    /// </summary>
    public async Task<IReadOnlyList<InstanceRuntimeStatus>> GetRuntimeStatusesAsync(
        CancellationToken cancellationToken = default)
    {
        if (_launchService is null)
            throw NotRegistered("launch");

        var manifests = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        var statuses = new List<InstanceRuntimeStatus>(manifests.Count);
        foreach (var manifest in manifests)
        {
            statuses.Add(await _launchService.GetStatusAsync(manifest.InstanceId, cancellationToken).ConfigureAwait(false));
        }

        return statuses;
    }

    /// <summary>Encerra a JVM da instancia; falso quando ela ja esta parada.</summary>
    public Task<bool> StopInstanceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        if (_launchService is null)
            throw NotRegistered("launch");
        return _launchService.StopAsync(instanceId, cancellationToken);
    }

    /// <summary>
    /// Reconciliacao de orfaos no startup: lock com PID vivo vira instancia
    /// readotada (sem iniciar uma segunda JVM), PID morto e lock corrompido sao
    /// removidos. Retorna um relatorio por lock encontrado.
    /// </summary>
    public Task<IReadOnlyList<InstanceReconciliation>> ReconcileOrphanedInstancesAsync(
        CancellationToken cancellationToken = default)
    {
        if (_launchService is null)
            throw NotRegistered("launch");
        return _launchService.ReconcileOrphanedInstancesAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- java

    public Task<IReadOnlyList<JavaRuntime>> ListJavaRuntimesAsync(CancellationToken cancellationToken = default) =>
        RequireJavaSelector().ListAsync(cancellationToken);

    public Task<JavaRuntime> ResolveJavaAsync(JavaRequirement requirement, CancellationToken cancellationToken = default) =>
        RequireJavaSelector().SelectRequiredAsync(requirement, cancellationToken);

    // ---------------------------------------------------------------- contas

    public Task<IReadOnlyList<AccountProfile>> GetProfilesAsync(CancellationToken cancellationToken = default) =>
        RequireAccountManager().GetProfilesAsync(cancellationToken);

    public Task<AccountProfile?> GetActiveProfileAsync(CancellationToken cancellationToken = default) =>
        RequireAccountManager().GetActiveProfileAsync(cancellationToken);

    public Task<AccountProfile> CreateOfflineProfileAsync(string playerName, CancellationToken cancellationToken = default) =>
        RequireAccountManager().CreateOfflineProfileAsync(playerName, cancellationToken);

    public Task<AccountProfile> SignInMicrosoftAsync(CancellationToken cancellationToken = default) =>
        RequireAccountManager().SignInMicrosoftAsync(cancellationToken);

    public Task SelectProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
        RequireAccountManager().SelectAsync(profileId, cancellationToken);

    public Task SignOutProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
        RequireAccountManager().SignOutAsync(profileId, cancellationToken);

    // ---------------------------------------------------------------- backend

    /// <summary>Manifest direto do backend, na mesma forma gravada em instance.json.</summary>
    public Task<LauncherManifest> FetchManifestAsync(
        string modpackId,
        string versionId,
        CancellationToken cancellationToken = default)
    {
        if (Api is null)
        {
            throw NotRegistered("backend");
        }

        return Api.GetManifestAsync(modpackId, versionId, cancellationToken);
    }

    public void Dispose()
    {
        // Fecha o launcher, nao o jogo: os handles sao soltos em modo detach.
        _launchService?.Dispose();
        _ownedHttpClient?.Dispose();
        GC.SuppressFinalize(this);
    }

    private static DefaultPathProvider CreateDefaultPaths(LauncherCoreOptions options)
    {
        if (options.Platform is null)
        {
            throw new LauncherException(
                LauncherErrorCode.PlatformUnsupported,
                "LauncherCore precisa de Platform (para calcular caminhos) ou PathProvider pronto.",
                new Dictionary<string, string> { ["option"] = "Platform|PathProvider" });
        }

        return new DefaultPathProvider(options.Platform, options.RootOverride);
    }

    private JavaRuntimeSelector RequireJavaSelector() =>
        _javaSelector ?? throw NotRegistered("Java");

    private IAccountManager RequireAccountManager() =>
        _accountManager ?? throw NotRegistered("contas");

    private static LauncherException NotRegistered(string adapter) =>
        new(
            LauncherErrorCode.PlatformUnsupported,
            $"Adapter de {adapter} nao registrado nesta plataforma.",
            new Dictionary<string, string> { ["adapter"] = adapter });

    /// <summary>
    /// Adapter de processos do jogo (proxima etapa: launch). Nulo ate a
    /// plataforma registrar — o Core nao finge que consegue iniciar o Minecraft.
    /// </summary>
    public IProcessManager? ProcessManager => _processManager;
}
