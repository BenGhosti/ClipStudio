using System.Globalization;
using System.Text;

namespace ClipStudio.Core;

/// <summary>Dateinamen-Schema: JJJJ-MM-TT_HH-MM-SS_Titel_kurzID.mkv (flache Bibliothek, keine Unterordner).</summary>
public static class ClipNaming
{
    public static string SanitizeTitle(string? title, int maxLength = 60)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Clip";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(title.Length);
        bool lastUnderscore = false;
        foreach (char ch in title.Trim())
        {
            char c = ch;
            if (char.IsControl(c) || Array.IndexOf(invalid, c) >= 0) c = '_';
            if (char.IsWhiteSpace(c)) c = '_';
            if (c == '_')
            {
                if (lastUnderscore) continue;
                lastUnderscore = true;
            }
            else
            {
                lastUnderscore = false;
            }
            sb.Append(c);
        }
        string result = sb.ToString().Trim('_', '.');
        if (result.Length > maxLength)
        {
            result = result[..maxLength].TrimEnd('_', '.');
        }
        return result.Length == 0 ? "Clip" : result;
    }

    public static string BuildFileName(DateTimeOffset recordedLocal, string title, string clipId, string extension = ".mkv")
    {
        string stamp = recordedLocal.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        string safeTitle = SanitizeTitle(title);
        string shortId = ShortId(clipId);
        return $"{stamp}_{safeTitle}_{shortId}{extension}";
    }

    public static string ShortId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return Guid.NewGuid().ToString("N")[..8];
        string clean = new(id.Where(char.IsLetterOrDigit).Take(8).ToArray());
        return clean.Length >= 4 ? clean.ToLowerInvariant() : clean.PadRight(8, '0');
    }

    public static string GetUniqueFilePath(string directory, string fileName)
    {
        string baseName = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate)) return candidate;
        for (int i = 2; i < 10000; i++)
        {
            candidate = Path.Combine(directory, $"{baseName}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(directory, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    /// <summary>Titel aus den Quellmonitoren: "Hauptmonitor", "Hauptmonitor + Monitor 2", ...</summary>
    public static string BuildMonitorTitle(IEnumerable<string> monitorLabels)
    {
        var list = monitorLabels.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
        if (list.Count == 0) return "Audio";
        // Hauptmonitor zuerst, danach Monitor 2, 3, ... in numerischer Reihenfolge.
        list = list.OrderBy(LabelSortKey).ToList();
        return string.Join(" + ", list);
    }

    /// <summary>Sortiert Monitor-Labels: "Main Monitor" zuerst, danach "Monitor 2", "Monitor 3", … numerisch.</summary>
    public static int CompareMonitorLabels(string? a, string? b) => LabelSortKey(a ?? string.Empty).CompareTo(LabelSortKey(b ?? string.Empty));

    private static int LabelSortKey(string label)
    {
        if (label.StartsWith("Main Monitor", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Hauptmonitor", StringComparison.OrdinalIgnoreCase)) return 1;
        var digits = new string(label.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out int n) ? n + 1 : 1000;
    }
}
