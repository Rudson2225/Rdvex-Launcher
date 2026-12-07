using System.Net;

namespace Rdvex.Launcher.Core.Infrastructure.Http;

/// <summary>
/// Fabrica do <see cref="HttpClient"/> usado pelos servicos de dados do
/// launcher (noticias e status de servidores).
///
/// <para>
/// A descompressao automatica cobre gzip, deflate e brotli: o feed de noticias
/// e a API de status respondem comprimido quando o cliente aceita. O chamador
/// e dono do cliente devolvido e deve descarta-lo.
/// </para>
/// </summary>
public static class LauncherHttpClient
{
    /// <summary>User-Agent obrigatorio para APIs publicas que recusam cliente anonimo.</summary>
    public const string UserAgent = "RdvexLauncher/1.0";

    public static HttpClient Create() =>
        new(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        });
}
