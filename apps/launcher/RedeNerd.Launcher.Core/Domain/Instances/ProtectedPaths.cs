using RedeNerd.Launcher.Core.Domain.Paths;

namespace RedeNerd.Launcher.Core.Domain.Instances;

/// <summary>
/// Dados do jogador que nenhuma operacao de integridade pode tocar.
///
/// <para>
/// <c>saves/</c> e intocavel por definicao do produto: verificar, reparar,
/// atualizar e instalar podem ler (para listar, no caso de diagnostico) mas
/// nunca escrever, substituir, mover ou apagar. A protecao e imposta em tres
/// camadas: o manifest rejeita entrada sob um prefixo protegido, os planos de
/// update/repair filtram qualquer caminho protegido, e o commit recusa gravar
/// la mesmo que uma camada anterior tenha falhado.
/// </para>
/// </summary>
public static class ProtectedPaths
{
    /// <summary>Prefixos relativos ao raiz da instancia. Comparados sem distincao de maiusculas.</summary>
    public static IReadOnlyList<string> Prefixes { get; } =
    [
        ".minecraft/saves",
        ".minecraft/screenshots",
        ".minecraft/logs",
        ".rn",
    ];

    /// <summary>Arquivo de estado da propria instancia: so o InstanceStore escreve nele.</summary>
    public static string ManifestFileName => InstanceLayout.ManifestFileName;

    public static bool IsProtected(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');

        if (normalized.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Prefixes.Any(prefix => PathRule.IsUnder(normalized, prefix));
    }
}
