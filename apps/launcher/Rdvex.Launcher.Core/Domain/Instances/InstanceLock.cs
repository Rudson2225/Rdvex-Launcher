using System.Text.Json.Serialization;

namespace Rdvex.Launcher.Core.Domain.Instances;

/// <summary>
/// Conteudo de <c>&lt;instancia&gt;/instance.lock</c>: a prova de que esta
/// instancia tem uma JVM viva e quem e ela.
///
/// <para>
/// O lock existe para sobreviver ao launcher. Se o processo do launcher morrer
/// (crash, update, SIGKILL), o Java continua rodando; na proxima abertura o
/// launcher le este arquivo, confere o PID e readota o processo em vez de
/// iniciar uma segunda JVM sobre a mesma instancia.
/// </para>
/// <para>
/// <b>Limitacao de PID reciclado:</b> um PID e unico apenas enquanto o processo
/// vive. Se a JVM morrer e o SO reutilizar o mesmo numero para outro processo,
/// o lock antigo aponta para um processo que nao e o jogo. Por isso a
/// reconciliacao nunca confia so no numero: quando o adapter informa
/// <see cref="Abstractions.IProcessHandle.ProcessName"/> e
/// <see cref="Abstractions.IProcessHandle.StartTimeUtc"/>, o nome e comparado
/// com <see cref="ExecutablePath"/> e o inicio do processo com
/// <see cref="StartedAtUtc"/> (processo iniciado depois do lock e sinal de
/// reciclagem). Sem essas informacoes resta a checagem de existencia, que nao
/// elimina a limitacao — documentada no relatorio da reconciliacao.
/// </para>
/// </summary>
public sealed record InstanceLock
{
    /// <summary>Versao do formato. Um leitor futuro recusa versao que nao entende.</summary>
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>PID do processo filho (a JVM), nunca o PID do launcher.</summary>
    [JsonPropertyName("pid")]
    public required int Pid { get; init; }

    [JsonPropertyName("instanceId")]
    public required string InstanceId { get; init; }

    [JsonPropertyName("startedAtUtc")]
    public required DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>Executavel Java usado no lancamento; serve de pista contra PID reciclado.</summary>
    [JsonPropertyName("executablePath")]
    public required string ExecutablePath { get; init; }

    /// <summary>
    /// Valida o conteudo depois do parse. JSON sintaticamente valido ainda pode
    /// descrever um lock impossivel (PID zero, versao futura, id vazio).
    /// </summary>
    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"instance.lock com schemaVersion {SchemaVersion}; esperado {CurrentSchemaVersion}.");
        }

        if (Pid <= 0)
        {
            throw new InvalidDataException($"instance.lock com PID invalido ({Pid}).");
        }

        if (!InstanceIdRule.IsValid(InstanceId))
        {
            throw new InvalidDataException($"instance.lock com instanceId invalido ('{InstanceId}').");
        }

        if (StartedAtUtc == default)
        {
            throw new InvalidDataException("instance.lock sem startedAtUtc.");
        }

        if (string.IsNullOrWhiteSpace(ExecutablePath))
        {
            throw new InvalidDataException("instance.lock sem executablePath.");
        }
    }
}
