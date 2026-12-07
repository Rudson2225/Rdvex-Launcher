namespace Rdvex.Launcher.Core.Abstractions.Settings;

/// <summary>Persistencia das preferencias do launcher.</summary>
public interface ILauncherSettingsStore
{
    /// <summary>Le as preferencias; ausencia ou conteudo invalido devolve os defaults.</summary>
    LauncherSettings Load();

    /// <summary>Grava as preferencias ja validadas.</summary>
    void Save(LauncherSettings settings);
}
