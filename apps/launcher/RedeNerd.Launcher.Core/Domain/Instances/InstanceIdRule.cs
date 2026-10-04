namespace RedeNerd.Launcher.Core.Domain.Instances;

/// <summary>
/// Identificador de instancia: nome de pasta. Precisa ser seguro em qualquer SO
/// (sem separador, sem <c>..</c>, sem drive) porque vira caminho — e previsivel
/// porque aparece em logs, diagnostico e na UI.
/// </summary>
public static class InstanceIdRule
{
    public const int MaxLength = 64;

    public static bool IsValid(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Length > MaxLength)
        {
            return false;
        }

        if (instanceId.StartsWith('-') || instanceId.EndsWith('-'))
        {
            return false;
        }

        return instanceId.All(static character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }

    public static void EnsureValid(string? instanceId)
    {
        if (!IsValid(instanceId))
        {
            throw new Errors.LauncherException(
                Errors.LauncherErrorCode.InvalidState,
                $"Identificador de instancia invalido: '{instanceId}'.",
                new Dictionary<string, string> { ["instanceId"] = instanceId ?? string.Empty });
        }
    }
}
