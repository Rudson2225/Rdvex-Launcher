using System.Text.RegularExpressions;

namespace RedeNerd.Launcher.Core.Domain.Accounts;

/// <summary>
/// Regra de nome de jogador do Java Edition, centralizada para que a UI, o
/// adapter de contas e o validador offline concordem.
///
/// <para>
/// 3 a 16 caracteres, apenas <c>A-Z a-z 0-9 _</c>. E a regra classica que os
/// servidores esperam; o Core nao impoe regras extras (acentos, espacos,
/// reservados) porque offline nao passa por validacao de Mojang — servidor pode
/// ser mais estrito, e isso e problema do servidor, nao do launcher.
/// </para>
/// </summary>
public static partial class PlayerNameRules
{
    public const int MinLength = 3;

    public const int MaxLength = 16;

    [GeneratedRegex("^[A-Za-z0-9_]{3,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string? playerName) =>
        !string.IsNullOrEmpty(playerName) && Pattern().IsMatch(playerName);

    /// <summary>Versao com motivo legivel para a UI mostrar sem traduzir codigo.</summary>
    public static bool TryValidate(string? playerName, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            reason = "Nome vazio.";
            return false;
        }

        if (playerName.Length < MinLength || playerName.Length > MaxLength)
        {
            reason = $"Nome precisa ter {MinLength} a {MaxLength} caracteres.";
            return false;
        }

        if (!Pattern().IsMatch(playerName))
        {
            reason = "Nome aceita apenas letras, numeros e underscore.";
            return false;
        }

        reason = null;
        return true;
    }
}
