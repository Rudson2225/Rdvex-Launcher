using System;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>Busca da topbar: nome, versão do Minecraft e loader, sem diferenciar caixa.</summary>
internal static class GlobalSearchFilter
{
    public static bool Matches(string? name, string? minecraftVersion, string? loader, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var text = query.Trim();
        return Contains(name, text)
            || Contains(minecraftVersion, text)
            || Contains(loader, text);
    }

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}
