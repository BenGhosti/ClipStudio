using System.Globalization;
using ClipStudio.Core;

namespace ClipStudio.App;

internal static class UiFormat
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string ClipTitle(DateTimeOffset startedAt)
    {
        var local = startedAt.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today) return $"Heute · {local:HH:mm:ss}";
        if (local.Date == today.AddDays(-1)) return $"Gestern · {local:HH:mm:ss}";
        return local.ToString("dd.MM.yyyy · HH:mm:ss", German);
    }

    public static string DurationShort(double seconds)
    {
        long total = Math.Max(0, (long)Math.Round(seconds));
        long h = total / 3600;
        long m = total / 60 % 60;
        long s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00} Std" : $"{m}:{s:00} Min";
    }

    public static string FileSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", German) + " GB";
        }
        if (bytes >= 1024L * 1024)
        {
            double mb = bytes / (1024.0 * 1024);
            return mb >= 100 ? Math.Round(mb).ToString("0", German) + " MB" : mb.ToString("0.0", German) + " MB";
        }
        if (bytes >= 1024)
        {
            return Math.Round(bytes / 1024.0).ToString("0", German) + " KB";
        }
        return bytes + " B";
    }

    public static string ClipMeta(ClipResult r)
    {
        string tracks;
        bool hasStems = r.StemWavPaths.Length >= 3;
        if (r.MultiTrackAvailable && hasStems) tracks = "MKV + WAV-Spuren";
        else if (r.MultiTrackAvailable) tracks = "4 Spuren im MKV";
        else if (hasStems) tracks = "3 Spuren als WAV";
        else tracks = "nur Mix-WAV";

        string meta = $"{DurationShort(r.DurationSeconds)} · {tracks} · {FileSize(r.SizeBytes)}";
        if (!string.IsNullOrWhiteSpace(r.Warning)) meta += " · Hinweis";
        return meta;
    }
}
