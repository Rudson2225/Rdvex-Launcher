using System;

namespace Rdvex.Launcher.Core.Abstractions.Api;

/// <summary>
/// Opções de configuração do HttpLauncherApi.
/// </summary>
public sealed class HttpLauncherApiOptions
{
    /// <summary>URL base da API do backend.</summary>
    public Uri BaseUrl { get; set; } = new Uri("http://localhost:5000");

    /// <summary>Timeout HTTP em segundos (padrão: 30s).</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>URL opcional que sobrescreve BaseUrl via variável de ambiente RDVEX_API_URL.</summary>
    public string? EnvironmentOverride { get; set; }
}