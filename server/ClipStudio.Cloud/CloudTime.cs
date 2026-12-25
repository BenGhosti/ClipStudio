using System.Globalization;

namespace ClipStudio.Cloud;

/// <summary>UTC timestamps in a fixed sortable ISO-8601 format, guaranteed strictly monotonic per process.</summary>
public static class CloudTime
{
    private const string Format = "yyyy-MM-ddTHH:mm:ss.fffffffZ";
    private static readonly object Gate = new();
    private static long _lastTicks;

    public static string NowIso()
    {
        lock (Gate)
        {
            long now = DateTime.UtcNow.Ticks;
            long next = Math.Max(now, _lastTicks + 1);
            _lastTicks = next;
            return new DateTime(next, DateTimeKind.Utc).ToString(Format, CultureInfo.InvariantCulture);
        }
    }

    public static string ToIso(DateTimeOffset value) => value.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

    public static DateTimeOffset? Parse(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return null;
        return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var v)
            ? v
            : null;
    }
}
