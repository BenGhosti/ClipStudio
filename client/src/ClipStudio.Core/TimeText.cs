using System.Globalization;

namespace ClipStudio.Core;

/// <summary>Zeitangaben für den Audio-Export: „12“, „12.5“, „0:12“, „0:12.5“, „1:02:03.5“ ↔ Sekunden.</summary>
public static class TimeText
{
    public static bool TryParse(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim().Replace(',', '.');
        foreach (char ch in s) if (!(char.IsDigit(ch) || ch == ':' || ch == '.')) return false;
        var parts = s.Split(':');
        if (parts.Length is < 1 or > 3) return false;
        double total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) return false;
            if (i < parts.Length - 1)
            {
                // Minuten/Stunden: ganze Zahlen
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int whole)) return false;
                total = total * 60 + whole;
            }
            else
            {
                // Sekunden dürfen Dezimalstellen haben (z. B. 0:07.5)
                if (!double.TryParse(parts[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double secs)) return false;
                total = total * 60 + secs;
            }
        }
        seconds = total;
        return total >= 0 && total < 24 * 3600;
    }

    /// <summary>Formatiert Sekunden als m:ss bzw. m:ss.f (nur wenn nötig mit Zehntel).</summary>
    public static string Format(double seconds)
    {
        long tenths = (long)Math.Round(Math.Max(0, seconds) * 10);
        long m = tenths / 600;
        long rem = tenths % 600;
        long sec = rem / 10;
        long frac = rem % 10;
        return frac == 0 ? $"{m}:{sec:00}" : $"{m}:{sec:00}.{frac}";
    }
}
