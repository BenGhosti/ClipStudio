using System.Diagnostics;

namespace ClipStudio.Core;

/// <summary>Sucht eine nutzbare FFmpeg-Installation (gebündelt, PATH, WinGet, übliche Orte).</summary>
public static class FfmpegLocator
{
    private static readonly object Gate = new();
    private static string? _cached;
    private static bool _searched;

    public static string? Find(bool forceRefresh = false)
    {
        lock (Gate)
        {
            if (_searched && !forceRefresh) return _cached;
            _searched = true;
            _cached = null;

            foreach (var candidate in EnumerateCandidates().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(candidate)) continue;
                    if (Validate(candidate))
                    {
                        _cached = candidate;
                        Log.Info("FFmpeg gefunden: " + candidate);
                        return candidate;
                    }
                }
                catch
                {
                    // nächsten Kandidaten probieren
                }
            }

            Log.Warn("Kein FFmpeg gefunden – Mehrspur-MKV ist nicht verfügbar, WAV-Spuren werden verwendet.");
            return null;
        }
    }

    /// <summary>Sucht ffprobe.exe (üblicherweise neben ffmpeg.exe oder im PATH).</summary>
    public static string? FindFfprobe()
    {
        try
        {
            var env = Environment.GetEnvironmentVariable("CLIPSTUDIO_FFPROBE");
            if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

            string? ffmpeg = Find();
            if (!string.IsNullOrWhiteSpace(ffmpeg))
            {
                string dir = Path.GetDirectoryName(ffmpeg) ?? string.Empty;
                string candidate = Path.Combine(dir, "ffprobe.exe");
                if (File.Exists(candidate)) return candidate;
            }

            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string cleaned = dir.Trim('"');
                if (cleaned.Length == 0) continue;
                string candidate = Path.Combine(cleaned, "ffprobe.exe");
                if (File.Exists(candidate)) return candidate;
            }

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local))
            {
                string link = Path.Combine(local, "Microsoft", "WinGet", "Links", "ffprobe.exe");
                if (File.Exists(link)) return link;
            }

            string c = @"C:\ffmpeg\bin\ffprobe.exe";
            if (File.Exists(c)) return c;
        }
        catch (Exception ex)
        {
            Log.Warn("ffprobe konnte nicht gesucht werden", ex);
        }
        return null;
    }

    public static void ResetCache()
    {
        lock (Gate)
        {
            _searched = false;
            _cached = null;
        }
    }

    private static IEnumerable<string> EnumerateCandidates()
    {
        var env = Environment.GetEnvironmentVariable("CLIPSTUDIO_FFMPEG");
        if (!string.IsNullOrWhiteSpace(env)) yield return env.Trim().Trim('"');

        string baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "ffmpeg.exe");
        yield return Path.Combine(baseDir, "tools", "ffmpeg.exe");
        yield return Path.Combine(baseDir, "ffmpeg", "bin", "ffmpeg.exe");

        // PATH
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = dir.Trim('"');
            if (cleaned.Length == 0) continue;
            yield return Path.Combine(cleaned, "ffmpeg.exe");
        }

        // WinGet-Links und -Pakete
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            yield return Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe");

            string packages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            List<string> packageDirs = [];
            try
            {
                if (Directory.Exists(packages))
                {
                    foreach (var dir in Directory.EnumerateDirectories(packages, "*FFmpeg*"))
                    {
                        packageDirs.Add(dir);
                    }
                }
            }
            catch
            {
                // ignorieren
            }

            foreach (var dir in packageDirs)
            {
                List<string> found = [];
                try
                {
                    found.AddRange(Directory.EnumerateFiles(dir, "ffmpeg.exe", SearchOption.AllDirectories));
                }
                catch
                {
                    // ignorieren
                }
                foreach (var f in found) yield return f;
            }
        }

        // Weitere übliche Installationsorte
        yield return @"C:\ffmpeg\bin\ffmpeg.exe";
        yield return @"C:\Program Files\ffmpeg\bin\ffmpeg.exe";
        yield return @"C:\ProgramData\chocolatey\bin\ffmpeg.exe";
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            yield return Path.Combine(profile, "scoop", "shims", "ffmpeg.exe");
        }
    }

    private static bool Validate(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-version");
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            // "-version" liefert nur wenige Zeilen, daher passen sie sicher in den Pipe-Puffer.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            Task.WaitAll([stdoutTask, stderrTask], 2000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
