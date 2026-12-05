using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Core.Tests.Support;

/// <summary>Log em memoria: a reconciliacao promete avisar quando descarta um lock.</summary>
internal sealed class RecordingLauncherLog : ILauncherLog
{
    public List<RecordedLogEntry> Entries { get; } = [];

    public IReadOnlyList<string> Warnings =>
        Entries
            .Where(static entry => entry.Level == LauncherLogLevel.Warning)
            .Select(static entry => entry.Message)
            .ToList();

    public void Log(
        LauncherLogLevel level,
        string category,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        Exception? exception = null) =>
        Entries.Add(new RecordedLogEntry(level, category, message, exception));
}

internal sealed record RecordedLogEntry(
    LauncherLogLevel Level,
    string Category,
    string Message,
    Exception? Exception);
