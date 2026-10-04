using RedeNerd.Launcher.Core.Domain.Errors;

namespace RedeNerd.Launcher.Core.Domain.Events;

/// <summary>
/// Estagio comum das operacoes longas. A UI mostra "baixando", "verificando",
/// "concluindo" sem precisar de tres enums quase identicos — e o tipo do evento
/// (<see cref="InstallProgressEvent"/>, <see cref="UpdateProgressEvent"/>,
/// <see cref="RepairProgressEvent"/>) ja diz qual operacao roda.
/// </summary>
public enum OperationStage
{
    Validating = 0,
    Scanning = 1,
    Diffing = 2,
    Downloading = 3,
    Verifying = 4,
    Staging = 5,
    Committing = 6,
    Completed = 7,
    RolledBack = 8,
}

/// <summary>
/// Evento do Core. Registro imutavel, sem referencia a UI: qualquer camada
/// (React, Avalonia, console de diagnostico) consome a mesma sequencia.
/// </summary>
public abstract record LauncherEvent
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Instancia afetada, quando a operacao for por instancia.</summary>
    public string? InstanceId { get; init; }
}

public sealed record DownloadProgressEvent : LauncherEvent
{
    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public long BytesCompleted { get; init; }

    public long BytesTotal { get; init; }

    /// <summary>Velocidade instantanea suavizada (EMA). 0 ate a primeira amostra.</summary>
    public double BytesPerSecond { get; init; }

    public TimeSpan? EstimatedTimeRemaining { get; init; }

    public string? CurrentFile { get; init; }

    public double Fraction => BytesTotal <= 0 ? 0d : Math.Clamp((double)BytesCompleted / BytesTotal, 0d, 1d);
}

public sealed record InstallProgressEvent : LauncherEvent
{
    public OperationStage Stage { get; init; }

    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public long BytesCompleted { get; init; }

    public long BytesTotal { get; init; }

    public string? InstanceName { get; init; }

    public string? CurrentFile { get; init; }
}

public sealed record UpdateProgressEvent : LauncherEvent
{
    public OperationStage Stage { get; init; }

    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public long BytesCompleted { get; init; }

    public long BytesTotal { get; init; }

    public string? CurrentFile { get; init; }
}

public sealed record RepairProgressEvent : LauncherEvent
{
    public OperationStage Stage { get; init; }

    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public long BytesCompleted { get; init; }

    public long BytesTotal { get; init; }

    public string? CurrentFile { get; init; }
}

public sealed record InstanceInstalledEvent : LauncherEvent
{
    public required string InstanceName { get; init; }

    public int FileCount { get; init; }

    public long TotalSize { get; init; }
}

public sealed record InstanceUpdatedEvent : LauncherEvent
{
    public int AddedCount { get; init; }

    public int RemovedCount { get; init; }

    public int ChangedCount { get; init; }
}

public sealed record InstanceRepairedEvent : LauncherEvent
{
    public int RepairedFileCount { get; init; }
}

public sealed record InstanceVerifiedEvent : LauncherEvent
{
    public int CheckedCount { get; init; }

    public int ProblemCount { get; init; }

    public bool IsHealthy { get; init; }
}

public sealed record GameStartingEvent : LauncherEvent
{
    public string? JavaExecutable { get; init; }
}

public sealed record GameRunningEvent : LauncherEvent
{
    public long ProcessId { get; init; }
}

public sealed record GameExitedEvent : LauncherEvent
{
    public int ExitCode { get; init; }

    public TimeSpan? Runtime { get; init; }
}

/// <summary>
/// Erro que a UI deve poder mostrar sem interpretar texto livre. Publicado
/// junto da excecao para que um assinante de eventos nunca fique sem saber que
/// algo falhou.
/// </summary>
public sealed record LauncherErrorEvent : LauncherEvent
{
    public LauncherErrorCode Code { get; init; }

    public required string Message { get; init; }

    public bool Retryable { get; init; }

    public string? Operation { get; init; }
}
