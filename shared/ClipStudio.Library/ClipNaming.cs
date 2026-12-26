using System.Globalization;
using System.Text;

namespace ClipStudio.Core;

/// <summary>Dateinamen-Schema: JJJJ-MM-TT_HH-MM-SS_Titel_kurzID.mkv (flache Bibliothek, keine Unterordner).</summary>
public static class ClipNaming
{
    private static readonly string[] ReservedNames =
        ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    /// <summary>
    /// Truncates text without ever splitting a surrogate pair / emoji / combined character sequence.
    /// The limit is the maximum UTF-16 length of the result (like <see cref="string.Length"/>).
    /// </summary>
    public static string TruncateTitle(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return string.Empty;
        if (text.Length <= maxLength) return text;
        var sb = new StringBuilder(maxLength);
        var en = StringInfo.GetTextElementEnumerator(text);
        while (en.MoveNext())
        {
            string element = en.GetTextElement();
            if (sb.Length + element.Length > maxLength) break;
            sb.Append(element);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Builds a safe file name fragment from any clip title: keeps letters, numbers, punctuation and emojis intact,
    /// replaces whitespace / invalid file name characters / control characters with a single underscore and never
    /// cuts a surrogate pair or emoji sequence in half. Reserved Windows device names (CON, NUL, COM1, ...) are
    /// prefixed with an underscore.
    /// </summary>
    public static string SanitizeTitle(string? title, int maxLength = 60)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Clip";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(title.Length);
        bool lastUnderscore = false;

        void AppendSeparator()
        {
            if (lastUnderscore || sb.Length == 0) return;
            sb.Append('_');
            lastUnderscore = true;
        }

        foreach (var rune in title.Trim().EnumerateRunes())
        {
            if (Rune.IsControl(rune) || rune.Value == 0 || Rune.IsWhiteSpace(rune))
            {
                AppendSeparator();
                continue;
            }
            if (rune.IsAscii && Array.IndexOf(invalid, (char)rune.Value) >= 0)
            {
                AppendSeparator();
                continue;
            }
            sb.Append(rune.ToString());
            lastUnderscore = false;
        }

        string result = sb.ToString().Trim('_', '.', ' ');
        if (result.Length == 0) return "Clip";
        if (IsReservedName(result)) result = "_" + result;
        if (result.Length > maxLength)
        {
            result = TruncateTitle(result, maxLength).TrimEnd('_', '.', ' ');
            if (result.Length == 0) return "Clip";
        }
        return result;
    }

    private static bool IsReservedName(string name)
    {
        string stem = name;
        int dot = stem.IndexOf('.');
        if (dot >= 0) stem = stem[..dot];
        stem = stem.Trim().ToUpperInvariant();
        return ReservedNames.Contains(stem, StringComparer.Ordinal);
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
