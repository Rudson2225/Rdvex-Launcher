using System;
using System.Globalization;

namespace Rdvex.Launcher.Desktop.ViewModels;

/// <summary>Registro imutavel de um download/instalacao encerrado.</summary>
public sealed class DownloadRecordViewModel
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public DownloadRecordViewModel(string name, string detail, string statusText, DateTimeOffset completedAt)
    {
        Name = name;
        Detail = detail;
        StatusText = statusText;
        CompletedAt = completedAt;
        CompletedAtText = completedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", PtBr);
    }

    public string Name { get; }

    public string Detail { get; }

    public string CompletedAtText { get; }

    public string StatusText { get; }

    public DateTimeOffset CompletedAt { get; }
}
