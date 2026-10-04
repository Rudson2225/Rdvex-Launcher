using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Abstractions.Accounts;
using RedeNerd.Launcher.Core.Abstractions.Api;
using RedeNerd.Launcher.Core.Abstractions.Downloads;

namespace RedeNerd.Launcher.Core.Api;

/// <summary>
/// Tudo que o <see cref="LauncherCore"/> precisa para existir.
///
/// <para>
/// Nada aqui e obrigatorio alem da plataforma: o Core monta os padroes
/// (arquivo real, HTTP, cache por hash, event bus) e aceita substituicao por
/// qualquer adapter — que e como plataforma, testes e o host injetam o seu.
/// </para>
/// <para>
/// Campos nulos com significado: <c>JavaManager</c>, <c>AccountManager</c>,
/// <c>Api</c> e <c>ProcessManager</c> nulos significam "esta plataforma ainda
/// nao registrou" e viram <c>PlatformUnsupported</c> quando consultados — nunca
/// lista vazia fingindo que nao ha nada.
/// </para>
/// </summary>
public sealed class LauncherCoreOptions
{
    /// <summary>Necessario quando <see cref="PathProvider"/> nao for informado: dele saem raiz e diretorios.</summary>
    public IPlatform? Platform { get; init; }

    /// <summary>Sobrescreve a raiz calculada pela plataforma (testes, portautil, instalacao movida).</summary>
    public string? RootOverride { get; init; }

    /// <summary>Caminhos prontos. Quando presente, <see cref="Platform"/> e ignorado.</summary>
    public IPathProvider? PathProvider { get; init; }

    public IFileSystem? FileSystem { get; init; }

    public IHashVerifier? HashVerifier { get; init; }

    /// <summary>Saida de log do host. Toda mensagem passa por redacao antes de sair do Core.</summary>
    public ILauncherLog? Log { get; init; }

    public ILauncherEventBus? EventBus { get; init; }

    /// <summary>Motor de download proprio do host. Quando nulo, o Core usa HTTP.</summary>
    public IDownloadManager? Downloads { get; init; }

    /// <summary>
    /// HttpClient do host. Precisa ter <c>Timeout = Timeout.InfiniteTimeSpan</c>:
    /// o motor tem prazos proprios e um timeout do HttpClient cortaria arquivo
    /// grande no meio mascarando erro de prazo. Quando nulo, o Core cria o seu.
    /// </summary>
    public HttpClient? HttpClient { get; init; }

    public DownloadOptions? DownloadOptions { get; init; }

    public IDownloadCache? DownloadCache { get; init; }

    public IJavaManager? JavaManager { get; init; }

    public IAccountManager? AccountManager { get; init; }

    public ILauncherApi? Api { get; init; }

    public IProcessManager? ProcessManager { get; init; }
}
