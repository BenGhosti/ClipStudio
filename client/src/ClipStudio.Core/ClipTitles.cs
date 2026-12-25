namespace ClipStudio.Core;

/// <summary>
/// Titel-Logik der Bibliothek: Clips mit automatisch erzeugtem Titel (Quellmonitore, "Audio", leer)
/// gelten als unbeschriftet und werden als „Untitled“ angezeigt – danach kann man filtern und suchen.
/// </summary>
public static class ClipTitles
{
    public const string Untitled = "Untitled";

    public static string[] SplitMonitors(string? monitors) =>
        string.IsNullOrWhiteSpace(monitors) ? [] : monitors.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Automatischer Titel eines Clips aus seinen Quellmonitoren ("Main Monitor + Monitor 2" bzw. "Audio").</summary>
    public static string AutoTitle(string? monitors)
    {
        var labels = SplitMonitors(monitors);
        return labels.Length == 0 ? "Audio" : ClipNaming.BuildMonitorTitle(labels);
    }

    /// <summary>True, wenn der Titel nur ein automatisch erzeugter Platzhalter ist (kein echter Name).</summary>
    public static bool IsUntitled(string? title, string? monitors)
    {
        string t = (title ?? string.Empty).Trim();
        if (t.Length == 0) return true;
        if (t.Equals(Untitled, StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("Audio", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("Clip", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(t, AutoTitle(monitors), StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsUntitled(LibraryClip clip) => IsUntitled(clip.Title, clip.Monitors);

    /// <summary>Titel, wie er in der Bibliothek angezeigt wird ("Untitled" für unbeschriftete Clips).</summary>
    public static string DisplayTitle(LibraryClip clip) => IsUntitled(clip) ? Untitled : clip.Title;

    public static string DisplayTitle(string? title, string? monitors) => IsUntitled(title, monitors) ? Untitled : (title ?? Untitled).Trim();
}
