namespace RedeNerd.Launcher.Core.Abstractions;

/// <summary>Um Java detectado na maquina ou provisionado pelo launcher.</summary>
public sealed record JavaRuntime
{
    public required string Id { get; init; }

    public required string ExecutablePath { get; init; }

    /// <summary>Texto completo de <c>java -version</c>, para o diagnostico.</summary>
    public required string VersionString { get; init; }

    /// <summary>Major (8, 17, 21, 25...). E o numero que compatibilidade de Minecraft usa.</summary>
    public required int MajorVersion { get; init; }

    public ArchitectureKind Architecture { get; init; } = ArchitectureKind.Unknown;

    public string? Vendor { get; init; }
}

/// <summary>
/// Requisito de uma versao do Minecraft/modpack. Campos opcionais: um
/// requisito incompleto (so major) continua sendo um requisito valido.
/// </summary>
public sealed record JavaRequirement
{
    public int? MinimumMajor { get; init; }

    public int? MaximumMajor { get; init; }

    public ArchitectureKind? Architecture { get; init; }

    /// <summary>Caminho do executavel exigido pelo publicador, quando declarado.</summary>
    public string? PreferredExecutablePath { get; init; }
}

/// <summary>
/// Porta de deteccao/selecao de Java.
///
/// <para>
/// <b>Dependencia:</b> o Core nao faz probe de caminho de SO (JAVA_HOME, PATH,
/// <c>Program Files\Java</c>, <c>/usr/lib/jvm</c>, registro do Windows) — isso
/// e trabalho de adapter por plataforma, que consome
/// <see cref="Application.Java.JavaRuntimeSelector"/> para escolher o runtime
/// compativel uma vez que a lista exista.
/// </para>
/// </summary>
public interface IJavaManager
{
    /// <summary>Enumera runtimes instalados/provisionados. Nao lanca quando nao achar nenhum: lista vazia.</summary>
    Task<IReadOnlyList<JavaRuntime>> DetectRuntimesAsync(CancellationToken cancellationToken);

    /// <summary>Menor caminho compativel: detecta e seleciona. Nulo quando nada atende.</summary>
    Task<JavaRuntime?> ResolveAsync(JavaRequirement requirement, CancellationToken cancellationToken);
}
