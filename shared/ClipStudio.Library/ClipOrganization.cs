namespace ClipStudio.Core;

/// <summary>Normalizes user categories and tags for storage in MKV tags and library.db.</summary>
public static class ClipOrganization
{
    public const int MaxCategoryLength = 60;
    public const int MaxTagLength = 32;
    public const int MaxTags = 24;

    public static string NormalizeCategory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var chars = new List<char>(value.Length);
        foreach (char ch in value.Trim())
        {
            if (char.IsControl(ch)) chars.Add(' ');
            else chars.Add(ch);
        }
        string s = string.Join(" ", new string(chars.ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= MaxCategoryLength ? s : s[..MaxCategoryLength].TrimEnd();
    }

    public static List<string> SplitTags(string? value)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(value)) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in value.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string tag = CleanTag(raw);
            if (tag.Length == 0 || !seen.Add(tag)) continue;
            result.Add(tag);
            if (result.Count >= MaxTags) break;
        }
        return result;
    }

    public static string NormalizeTags(string? value) => string.Join(", ", SplitTags(value));

    private static string CleanTag(string raw)
    {
        var chars = new List<char>(raw.Length);
        foreach (char ch in raw)
        {
            if (char.IsControl(ch)) continue;
            chars.Add(ch);
        }
        string s = new string(chars.ToArray()).Trim();
        if (s.Length > MaxTagLength) s = s[..MaxTagLength].TrimEnd();
        return s;
    }
}
