using Rdvex.Launcher.Core.Abstractions.Settings;

namespace Rdvex.Launcher.Core.Abstractions.Instances;

/// <summary>
/// Preferencias de uma instancia que nao pertencem ao <c>instance.json</c>.
///
/// <para>
/// O manifest descreve o conteudo do pacote (fonte unica de verdade para
/// verify/repair); RAM, Java e argumentos sao escolhas do jogador e mudam sem
/// reinstalar nada. Por isso moram em <c>instance-settings.json</c>, na raiz da
/// instancia e fora de <c>.rn</c> (que e recriado por reparos).
/// </para>
/// <para>
/// Todo campo nulo significa "usar a preferencia global". O store nunca grava
/// valores fora da faixa aceita: memoria e limitada a 256..65536 MB e um par
/// Min &gt; Max volta para nulo (global).
/// </para>
/// </summary>
public sealed record InstanceSettings
{
    public const int CurrentSchemaVersion = 1;

    public const int MinimumAllowedMemoryMb = LauncherSettings.MinimumAllowedMemoryMb;

    public const int MaximumAllowedMemoryMb = LauncherSettings.MaximumAllowedMemoryMb;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Memoria inicial da JVM (-Xms), em MB. Nulo usa a global.</summary>
    public int? MinMemoryMb { get; init; }

    /// <summary>Memoria maxima da JVM (-Xmx), em MB. Nulo usa a global.</summary>
    public int? MaxMemoryMb { get; init; }

    /// <summary>Executavel Java fixo desta instancia. Nulo usa o global/selecao automatica.</summary>
    public string? JavaExecutablePath { get; init; }

    /// <summary>Argumentos extras da JVM. Nulo ou em branco nao adiciona nada.</summary>
    public string? AdditionalJvmArguments { get; init; }
}
