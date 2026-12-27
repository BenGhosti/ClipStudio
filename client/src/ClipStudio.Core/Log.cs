using System.Globalization;

namespace ClipStudio.Core;

public static class Log
{
    private static readonly object Gate = new();
    private static DateTime _lastCleanupDay = DateTime.MinValue;

    public static string LogFilePath
    {
        get
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogsDir);
            }
            catch
            {
                // ignore
            }
            return Path.Combine(AppPaths.LogsDir, $"clipstudio-{DateTime.Now:yyyyMMdd}.log");
        }
    }

    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN ", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{level}] {message}";
            if (ex != null)
            {
                line += Environment.NewLine + "    " + ex.GetType().Name + ": " + ex.Message;
                if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                {
                    line += Environment.NewLine + "    " + ex.StackTrace!.Replace("\n", Environment.NewLine + "    ");
                }
            }

            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogsDir);
                File.AppendAllText(LogFilePath, line + Environment.NewLine);
                CleanupOldLogsLocked();
            }
        }
        catch
        {
            // Logging darf niemals eine Aufnahme stören.
        }
    }

    /// <summary>Keeps the log folder bounded: keeps the 30 most recent daily log files.</summary>
    private static void CleanupOldLogsLocked()
    {
        var today = DateTime.Today;
        if (_lastCleanupDay == today) return;
        _lastCleanupDay = today;
        try
        {
            var files = new DirectoryInfo(AppPaths.LogsDir).GetFiles("clipstudio-*.log");
            if (files.Length <= 30) return;
            foreach (var f in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(30))
            {
                try { f.Delete(); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
    }
}
