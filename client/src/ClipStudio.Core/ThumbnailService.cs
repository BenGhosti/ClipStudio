using System.Diagnostics;

namespace ClipStudio.Core;

/// <summary>
/// Erzeugt Vorschaubilder (JPEG) für die Bibliotheks-Karten aus der ersten Videospur eines Clips
/// und legt sie im Cache des Datenordners ab (cache\thumbs). Der Dateiname enthält Größe und mtime,
/// damit geänderte/umbenannte Clips automatisch ein neues Bild bekommen.
/// </summary>
public static class ThumbnailService
{
    public static string ThumbsDir(string dataDir) => Path.Combine(dataDir, "cache", "thumbs");

    public static string PathFor(string dataDir, LibraryClip clip)
    {
        string id = new string(clip.Id.Where(char.IsLetterOrDigit).ToArray());
        if (id.Length == 0) id = "clip";
        if (id.Length > 24) id = id[..24];
        return Path.Combine(ThumbsDir(dataDir), $"{id}_{clip.SizeBytes}_{clip.MtimeUtcTicks}.jpg");
    }

    /// <summary>Liefert den Pfad zum Vorschaubild; erzeugt es bei Bedarf mit FFmpeg. null = kein Video/kein FFmpeg/Fehler.</summary>
    public static async Task<string?> EnsureAsync(LibraryClip clip, string dataDir, string ffmpegPath, CancellationToken ct = default, string? inputHeaders = null)
    {
        if (clip.VideoTracks <= 0) return null;
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)) return null;
        bool remote = CloudMediaInput.IsHttpUrl(clip.FilePath);
        if (!remote && !File.Exists(clip.FilePath)) return null;
        string path = PathFor(dataDir, clip);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 500) return path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp.jpg";
            double seek = Math.Clamp(Math.Min(1.0, clip.DurationSeconds * 0.2), 0.0, 2.0);
            var args = MediaCommands.ThumbnailArgs(clip.FilePath, 0, seek, temp, 480, inputHeaders);
            var psi = new ProcessStartInfo(ffmpegPath)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* ignore */ }
                return null;
            }
            _ = await errTask.ConfigureAwait(false);
            if (proc.ExitCode == 0 && File.Exists(temp) && new FileInfo(temp).Length > 500)
            {
                File.Move(temp, path, overwrite: true);
                return path;
            }
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* ignore */ }
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            Log.Warn("Thumbnail could not be created for " + clip.FileName, ex);
            return null;
        }
    }

    /// <summary>Entfernt alte Vorschaubilder (z. B. von umbenannten/geänderten Clips) aus dem Cache.</summary>
    public static void CleanupOld(string dataDir, TimeSpan maxAge)
    {
        try
        {
            string dir = ThumbsDir(dataDir);
            if (!Directory.Exists(dir)) return;
            var cutoff = DateTime.UtcNow - maxAge;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
    }

    public static void DeleteForClip(string dataDir, string clipId)
    {
        try
        {
            string dir = ThumbsDir(dataDir);
            if (!Directory.Exists(dir)) return;
            string id = new string(clipId.Where(char.IsLetterOrDigit).ToArray());
            if (id.Length == 0) return;
            if (id.Length > 24) id = id[..24];
            foreach (var f in Directory.EnumerateFiles(dir, id + "_*.jpg"))
            {
                try { File.Delete(f); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
    }
}
