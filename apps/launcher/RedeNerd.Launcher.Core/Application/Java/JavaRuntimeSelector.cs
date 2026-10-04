using RedeNerd.Launcher.Core.Abstractions;
using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Core.Application.Java;

/// <summary>
/// Escolhe o runtime Java compativel a partir da lista que o adapter de
/// plataforma detectou.
///
/// <para>
/// O Core nao sabe onde Java mora no SO (isso e <see cref="IJavaManager"/>,
/// implementado por plataforma). Aqui esta apenas a decisao, que e a mesma em
/// Windows, Linux, macOS e Android — e por isso precisa ser testavel sem SO.
/// </para>
/// <para>
/// <b>Regra de escolha:</b> entre os compativeis, o mais proximo do piso que o
/// publicador pediu (menor major que satisfaz), desempatado por id. Escolher o
/// "mais novo disponivel" parece generoso e quebra modpacks testados em 17 que
/// nao foram testados em 25; piso e teto sao parte do contrato do pacote.
/// </para>
/// </summary>
public sealed class JavaRuntimeSelector
{
    private readonly IJavaManager _javaManager;
    private readonly ILauncherLog _log;

    public JavaRuntimeSelector(IJavaManager javaManager, ILauncherLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(javaManager);
        _javaManager = javaManager;
        _log = log ?? NullLauncherLog.Instance;
    }

    public Task<IReadOnlyList<JavaRuntime>> ListAsync(CancellationToken cancellationToken = default) =>
        _javaManager.DetectRuntimesAsync(cancellationToken);

    /// <summary>Compatibilidade pura: sem IO, sem decisao de ordem.</summary>
    public static bool IsCompatible(JavaRuntime runtime, JavaRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(requirement);

        if (requirement.MinimumMajor is { } minimum && runtime.MajorVersion < minimum)
        {
            return false;
        }

        if (requirement.MaximumMajor is { } maximum && runtime.MajorVersion > maximum)
        {
            return false;
        }

        if (requirement.Architecture is { } wanted &&
            wanted != ArchitectureKind.Unknown &&
            runtime.Architecture != ArchitectureKind.Unknown &&
            runtime.Architecture != wanted)
        {
            // Arquitetura desconhecida passa (nao ha prova de conflito);
            // arquitetura conhecida e diferente nao atende — rodar em camada de
            // emulacao e surpresa, nao solucao.
            return false;
        }

        return true;
    }

    /// <summary>Nulo quando nada atende: quem chama decide entre instalar Java ou avisar.</summary>
    public async Task<JavaRuntime?> SelectAsync(JavaRequirement requirement, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requirement);

        var runtimes = await _javaManager.DetectRuntimesAsync(cancellationToken).ConfigureAwait(false);
        var compatible = runtimes
            .Where(runtime => IsCompatible(runtime, requirement))
            .ToList();

        var selected = Pick(compatible, requirement);

        if (selected is not null)
        {
            _log.Debug(
                "java",
                $"Runtime selecionado: {selected.Id} (major {selected.MajorVersion}) para requisito {Describe(requirement)}.");
        }

        return selected;
    }

    /// <summary>Mesma escolha, mas com erro tipado em vez de nulo — e o que a UI consome.</summary>
    public async Task<JavaRuntime> SelectRequiredAsync(
        JavaRequirement requirement,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requirement);

        var runtimes = await _javaManager.DetectRuntimesAsync(cancellationToken).ConfigureAwait(false);
        if (runtimes.Count == 0)
        {
            throw new LauncherException(
                LauncherErrorCode.JavaNotFound,
                "Nenhum Java foi encontrado nesta maquina.",
                new Dictionary<string, string> { ["requirement"] = Describe(requirement) });
        }

        var selected = Pick(runtimes.Where(runtime => IsCompatible(runtime, requirement)).ToList(), requirement);
        if (selected is not null)
        {
            _log.Debug(
                "java",
                $"Runtime selecionado: {selected.Id} (major {selected.MajorVersion}) para requisito {Describe(requirement)}.");
            return selected;
        }

        throw new LauncherException(
            LauncherErrorCode.JavaIncompatible,
            $"O Java instalado nao atende a esta versao do Minecraft ({Describe(requirement)}).",
            new Dictionary<string, string>
            {
                ["requirement"] = Describe(requirement),
                ["detected"] = string.Join(", ", runtimes.Select(runtime => runtime.MajorVersion)),
            });
    }

    private static JavaRuntime? Pick(List<JavaRuntime> compatible, JavaRequirement requirement)
    {
        if (compatible.Count == 0)
        {
            return null;
        }

        return compatible
            .OrderBy(runtime => PreferredExecutable(runtime, requirement) ? 0 : 1)
            .ThenBy(runtime => MatchesArchitecture(runtime, requirement) ? 0 : 1)
            .ThenBy(static runtime => runtime.MajorVersion)
            .ThenBy(static runtime => runtime.Id, StringComparer.Ordinal)
            .First();
    }

    private static bool PreferredExecutable(JavaRuntime runtime, JavaRequirement requirement) =>
        !string.IsNullOrWhiteSpace(requirement.PreferredExecutablePath) &&
        string.Equals(runtime.ExecutablePath, requirement.PreferredExecutablePath, StringComparison.Ordinal);

    private static bool MatchesArchitecture(JavaRuntime runtime, JavaRequirement requirement) =>
        requirement.Architecture is { } wanted &&
        wanted != ArchitectureKind.Unknown &&
        runtime.Architecture == wanted;

    private static string Describe(JavaRequirement requirement) =>
        requirement.MinimumMajor is { } min
            ? requirement.MaximumMajor is { } max
                ? $"major {min}..{max}"
                : $"major >= {min}"
            : "sem piso declarado";
}
