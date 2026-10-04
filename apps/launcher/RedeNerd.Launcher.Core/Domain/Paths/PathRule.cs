namespace RedeNerd.Launcher.Core.Domain.Paths;

/// <summary>
/// O unico ponto do Core onde caminho relativo de manifest e convertido em
/// caminho de disco.
///
/// <para>
/// Manifests nao podem conter caminhos absolutos, separadores de plataforma ou
/// <c>..</c> — eles viajam entre Windows, Linux, macOS e Android. Por isso o
/// manifest e sempre normalizado para <c>/</c> e so na fronteira do disco o
/// <c>Path.DirectorySeparatorChar</c> entra (via <see cref="ResolveUnder"/>).
/// </para>
/// <para>
/// Nenhum codigo do Core escreve "/" ou "\" literalmente para montar caminho:
/// quem monta caminho e <see cref="ResolveUnder"/> (relativo) ou
/// <see cref="System.IO.Path"/> (absoluto da plataforma).
/// </para>
/// </summary>
public static class PathRule
{
    /// <summary>
    /// Normaliza um caminho de manifest para a forma canonica <c>a/b/c</c>.
    /// Aceita <c>\</c> (provedores Windows) e recusa tudo que poderia sair da
    /// instancia ou virar um caminho absoluto.
    /// </summary>
    public static string Normalize(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw Invalid(relativePath ?? string.Empty, "e vazio.");
        }

        var path = relativePath.Trim().Replace('\\', '/');

        if (path.Contains('\0'))
        {
            throw Invalid(relativePath, "contem byte nulo.");
        }

        if (path.StartsWith('/'))
        {
            throw Invalid(relativePath, "e absoluto.");
        }

        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            throw Invalid(relativePath, "contem unidade (ex.: C:).");
        }

        if (path.Contains(':'))
        {
            throw Invalid(relativePath, "contem ':' (proibido em caminho de instancia).");
        }

        if (path.EndsWith('/'))
        {
            throw Invalid(relativePath, "aponta para um diretorio, nao para um arquivo.");
        }

        var segments = path.Split('/', StringSplitOptions.None);
        var normalized = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment.Length == 0)
            {
                // "a//b": colapso silencioso aqui mudaria o caminho. Recusar e
                // mais honesto do que aceitar um manifest ambiguo.
                throw Invalid(relativePath, "contem segmento vazio.");
            }

            if (segment is "." or "..")
            {
                throw Invalid(relativePath, "contem segmento de navegacao '.' ou '..'.");
            }

            if (segment.Contains('\\'))
            {
                throw Invalid(relativePath, "contem separador invertido dentro do segmento.");
            }

            normalized.Add(segment);
        }

        return string.Join('/', normalized);
    }

    /// <summary>Versao nao-excecao: usada por validadores que querem acumular problemas.</summary>
    public static bool TryNormalize(string? relativePath, out string normalized, out string? reason)
    {
        try
        {
            normalized = Normalize(relativePath);
            reason = null;
            return true;
        }
        catch (Errors.LauncherException exception)
        {
            normalized = string.Empty;
            reason = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Combina raiz + caminho relativo e prova que o resultado continua dentro
    /// da raiz. Defesa em profundidade: mesmo que uma validacao anterior falhe,
    /// um <c>..</c> que chegue aqui nao escapa.
    /// </summary>
    public static string ResolveUnder(string root, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var normalized = Normalize(relativePath);
        var segments = normalized.Split('/');

        var fullRoot = Path.GetFullPath(root);
        var candidate = Path.GetFullPath(Path.Join(fullRoot, Path.Combine(segments)));
        var relative = Path.GetRelativePath(fullRoot, candidate);

        if (relative is ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw Invalid(relativePath, "sairia da raiz da instancia.");
        }

        return candidate;
    }

    /// <summary>True quando <paramref name="relativePath"/> esta sob <paramref name="prefix"/>.</summary>
    public static bool IsUnder(string relativePath, string prefix)
    {
        var path = relativePath.Replace('\\', '/').TrimStart('/');
        var cleanPrefix = prefix.Replace('\\', '/').TrimEnd('/');

        return path.Equals(cleanPrefix, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(cleanPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static Errors.LauncherException Invalid(string relativePath, string reason) =>
        new(
            Errors.LauncherErrorCode.ManifestInvalid,
            $"Caminho invalido no manifest: '{relativePath}' {reason}",
            new Dictionary<string, string> { ["path"] = relativePath, ["reason"] = reason });
}
