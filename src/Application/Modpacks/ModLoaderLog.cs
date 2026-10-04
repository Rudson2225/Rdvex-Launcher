using Microsoft.Extensions.Logging;

namespace RedeNerd.Application.Modpacks;

/// <summary>
/// Source-generated log messages for the mod loader catalogue.
///
/// Generated rather than written inline because the catalogue logs on every failed
/// upstream probe, including one per loader per Minecraft version: a template parsed
/// and formatted per call is work a hostile or flaky upstream can make happen at will.
/// </summary>
internal static partial class ModLoaderLog
{
    [LoggerMessage(
        EventId = 1101,
        Level = LogLevel.Warning,
        Message = "Falha ao consultar releases de {LoaderId} para o Minecraft {MinecraftVersion}.")]
    public static partial void CatalogueQueryFailed(ILogger logger, Exception exception, string loaderId, string minecraftVersion);

    [LoggerMessage(
        EventId = 1102,
        Level = LogLevel.Warning,
        Message = "Catalogue {Url} respondeu {StatusCode}.")]
    public static partial void CatalogueAnswered(ILogger logger, string url, int statusCode);

    [LoggerMessage(
        EventId = 1103,
        Level = LogLevel.Warning,
        Message = "Catalogue {Url} devolveu um corpo ilegível.")]
    public static partial void CatalogueUnreadable(ILogger logger, Exception exception, string url);

    [LoggerMessage(
        EventId = 1104,
        Level = LogLevel.Warning,
        Message = "{LoaderName} não publica nenhuma versão para o Minecraft {MinecraftVersion}.")]
    public static partial void NoReleaseForMinecraft(ILogger logger, string loaderName, string minecraftVersion);

    [LoggerMessage(
        EventId = 1105,
        Level = LogLevel.Warning,
        Message = "Loader {LoaderId} {RequestedVersion} requisitado para {MinecraftVersion}, mas o catalogue local só conhece {KnownVersion}.")]
    public static partial void UnknownLoaderVersion(ILogger logger, string loaderId, string requestedVersion, string minecraftVersion, string knownVersion);

    [LoggerMessage(
        EventId = 1106,
        Level = LogLevel.Warning,
        Message = "{LoaderId} não publica nenhum loader para o Minecraft {MinecraftVersion}.")]
    public static partial void EmptyCatalogue(ILogger logger, string loaderId, string minecraftVersion);
}