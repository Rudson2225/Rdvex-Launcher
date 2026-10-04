namespace RedeNerd.Launcher.Core.Domain.Instances;

/// <summary>
/// Estado operacional de uma instância (simplificado).
/// </summary>
public enum InstanceStatus
{
    Ready = 0,
    Error = 1,
    Busy = 2,
}