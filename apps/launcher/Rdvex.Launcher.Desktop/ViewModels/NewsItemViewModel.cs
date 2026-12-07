using System;
using System.Diagnostics;
using System.Globalization;
using Rdvex.Launcher.Core.Abstractions.Api;

namespace Rdvex.Launcher.Desktop.ViewModels;

public sealed class NewsItemViewModel
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public NewsItemViewModel(NewsItem item)
    {
        Title = item.Title;
        Summary = string.IsNullOrWhiteSpace(item.Summary) ? string.Empty : item.Summary.Trim();
        Url = item.Url;
        DateText = item.PublishedAt?.ToLocalTime().ToString("dd/MM/yyyy", PtBr) ?? string.Empty;
        SourceText = "Modrinth";
    }

    public string Title { get; }
    public string Summary { get; }
    public string? Url { get; }
    public string DateText { get; }
    public string SourceText { get; }
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);

    public void Open()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
        }
        catch
        {
            // Abertura best-effort: o link também fica visível para cópia.
        }
    }
}
