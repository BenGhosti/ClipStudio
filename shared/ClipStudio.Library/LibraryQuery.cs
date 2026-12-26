using System.Globalization;

namespace ClipStudio.Core;

/// <summary>Filter- und Sortierkriterien der Bibliothek (Suche, Quelle, Titel-Art, Monitor, Presence, Gerät, Reihenfolge).</summary>
public sealed class LibraryQuery
{
    public string Text { get; set; } = string.Empty;
    /// <summary>all | clipstudio | medal | external</summary>
    public string Source { get; set; } = "all";
    /// <summary>all | untitled | named</summary>
    public string TitleKind { get; set; } = "all";
    /// <summary>all | none (Audio only) | monitor label (e.g. "Main Monitor")</summary>
    public string Monitor { get; set; } = "all";
    /// <summary>all | local (This PC) | cloudOnly | notInCloud (Only on this PC) | both</summary>
    public string Presence { get; set; } = "all";
    /// <summary>all | device name (case-insensitive)</summary>
    public string Device { get; set; } = "all";
    /// <summary>Only pinned/favorite clips (legacy; pin UI removed).</summary>
    public bool PinnedOnly { get; set; }
    /// <summary>all | uncategorized | category name (case-insensitive)</summary>
    public string Category { get; set; } = "all";
    /// <summary>visible (default) | hidden | all</summary>
    public string HiddenMode { get; set; } = "visible";
    /// <summary>Tag filter (exact tag, case-insensitive); empty = all tags.</summary>
    public string Tag { get; set; } = string.Empty;
    /// <summary>newest | oldest | title | largest | longest</summary>
    public string Sort { get; set; } = "newest";

    public bool Matches(LibraryClip c)
    {
        if (Source != "all" && !string.Equals(c.Source, Source, StringComparison.OrdinalIgnoreCase)) return false;

        bool untitled = ClipTitles.IsUntitled(c);
        if (TitleKind == "untitled" && !untitled) return false;
        if (TitleKind == "named" && untitled) return false;

        if (Monitor == "none")
        {
            if (c.VideoTracks > 0) return false;
        }
        else if (Monitor != "all")
        {
            if (!ClipTitles.SplitMonitors(c.Monitors).Any(m => string.Equals(m, Monitor, StringComparison.OrdinalIgnoreCase))) return false;
        }

        switch (Presence.ToLowerInvariant())
        {
            case "local":
                if (!c.IsLocal) return false;
                break;
            case "cloudonly":
                if (!c.IsCloudOnly) return false;
                break;
            case "notincloud":
                if (c.IsCloud || c.CloudTombstone) return false;
                break;
            case "both":
                if (!(c.IsLocal && c.IsCloud)) return false;
                break;
        }

        if (Device != "all")
        {
            string dn = c.DeviceName ?? string.Empty;
            if (!string.Equals(dn, Device, StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (PinnedOnly && !c.Pinned) return false;
        if (HiddenMode == "visible" && c.Hidden) return false;
        if (HiddenMode == "hidden" && !c.Hidden) return false;
        if (Category == "uncategorized")
        {
            if (!string.IsNullOrWhiteSpace(c.Category)) return false;
        }
        else if (Category != "all" && !string.Equals(c.Category ?? string.Empty, Category, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(Tag))
        {
            string tag = Tag.Trim();
            bool found = (c.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
            if (!found) return false;
        }

        string q = Text.Trim();
        if (q.Length == 0) return true;
        string hay = BuildHaystack(c);
        foreach (var term in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string t = term.ToLowerInvariant();
            if (t == "untitled")
            {
                if (!untitled) return false;
                continue;
            }
            if (t == "named")
            {
                if (untitled) return false;
                continue;
            }
            if (!hay.Contains(t, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static string BuildHaystack(LibraryClip c)
    {
        var local = c.RecordedAtLocal;
        var parts = new List<string>
        {
            c.Title, ClipTitles.DisplayTitle(c), c.Monitors, c.SourceLabel, c.ModeLabel,
            c.OriginalFileName ?? string.Empty, c.FileName, c.ResolutionLabel, c.TracksLabel,
            c.VideoCodec, c.AudioCodec, c.DeviceName ?? string.Empty,
            local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            local.ToString("HH:mm", CultureInfo.InvariantCulture),
            ClipTitles.IsUntitled(c) ? "untitled" : "named",
            c.IsCloudOnly ? "cloud cloud only" : c.IsLocal ? "this pc local" : string.Empty,
            c.IsCloud ? "cloud" : string.Empty,
            c.CloudTombstone ? "removed from cloud" : string.Empty,
            c.PendingUpload ? "uploading pending" : string.Empty,
            c.Pinned ? "favorite pinned" : string.Empty,
            c.Category ?? string.Empty,
            c.Tags ?? string.Empty,
            c.Hidden ? "hidden" : string.Empty
        };
        return string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p))).ToLowerInvariant();
    }

    public List<LibraryClip> Apply(IEnumerable<LibraryClip> clips)
    {
        IEnumerable<LibraryClip> q = clips.Where(Matches);
        q = Sort switch
        {
            "oldest" => q.OrderBy(c => c.RecordedAtUtc).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase),
            "title" => q.OrderBy(c => ClipTitles.DisplayTitle(c), StringComparer.OrdinalIgnoreCase).ThenByDescending(c => c.RecordedAtUtc),
            "largest" => q.OrderByDescending(c => c.SizeBytes).ThenByDescending(c => c.RecordedAtUtc),
            "longest" => q.OrderByDescending(c => c.DurationSeconds).ThenByDescending(c => c.RecordedAtUtc),
            _ => q.OrderByDescending(c => c.RecordedAtUtc).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
        };
        return q.ToList();
    }
}
