using System.Globalization;

namespace ClipStudio.Core;

public enum ExportFormat
{
    Mp4,
    Mkv
}

public sealed class ExportAudioTrack
{
    public int StreamIndex { get; init; }
    public string Title { get; init; } = string.Empty;
    public double Gain { get; set; } = 1.0; // 0..2 (200 %)
    public bool Enabled { get; set; } = true;
}

public sealed class ExportOptions
{
    public string OutputDirectory { get; init; } = string.Empty;
    public ExportFormat Format { get; init; } = ExportFormat.Mp4;
    public int VideoTrackIndex { get; init; }
    public bool AllVideoTracks { get; init; }
    public List<ExportAudioTrack> AudioTracks { get; init; } = [];
    public int AudioBitrateKbps { get; init; } = 192;
}

/// <summary>
/// Exportiert einen Bibliotheks-Clip (Master-MKV) mit neu gemischten Audiospuren.
/// Video wird per Stream-Copy übernommen (kein Neuencodieren), nur Audio wird neu gemischt/encodiert.
/// </summary>
public static class ExportService
{
    public static async Task<string> ExportAsync(string ffmpegPath, string sourceMkvPath, string title, DateTimeOffset recordedAtLocal, string clipId, ExportOptions options)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException("FFmpeg wurde nicht gefunden.");
        if (!File.Exists(sourceMkvPath)) throw new FileNotFoundException("Quell-Clip nicht gefunden.", sourceMkvPath);
        string outDir = string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : options.OutputDirectory;
        Directory.CreateDirectory(outDir);

        var activeAudio = options.AudioTracks.Where(t => t.Enabled && t.Gain > 0.0001).ToList();
        if (activeAudio.Count == 0) throw new InvalidOperationException("Mindestens eine Audiospur muss aktiviert sein.");

        string ext = options.Format == ExportFormat.Mp4 ? ".mp4" : ".mkv";
        string fileName = ClipNaming.BuildFileName(recordedAtLocal, title, clipId, ext);
        string outPath = ClipNaming.GetUniqueFilePath(outDir, fileName);
        string tempPath = Path.Combine(outDir, "." + Path.GetFileName(outPath) + ".tmp" + ext);

        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
            "-i", sourceMkvPath
        };

        // Video-Mapping
        if (options.AllVideoTracks)
        {
            args.AddRange(["-map", "0:v"]);
        }
        else
        {
            args.AddRange(["-map", $"0:v:{Math.Max(0, options.VideoTrackIndex)}"]);
        }

        // Audio-Filter
        string filter;
        if (activeAudio.Count == 1)
        {
            var t = activeAudio[0];
            filter = $"[0:a:{t.StreamIndex}]volume={t.Gain.ToString("0.###", CultureInfo.InvariantCulture)},alimiter=limit=0.98[aout]";
        }
        else
        {
            var parts = new List<string>();
            for (int i = 0; i < activeAudio.Count; i++)
            {
                var t = activeAudio[i];
                parts.Add($"[0:a:{t.StreamIndex}]volume={t.Gain.ToString("0.###", CultureInfo.InvariantCulture)}[a{i}]");
            }
            string labels = string.Concat(Enumerable.Range(0, activeAudio.Count).Select(i => $"[a{i}]"));
            parts.Add($"{labels}amix=inputs={activeAudio.Count}:normalize=0:dropout_transition=0,alimiter=limit=0.98[aout]");
            filter = string.Join(";", parts);
        }
        args.AddRange(["-filter_complex", filter, "-map", "[aout]"]);

        args.AddRange(["-map_metadata", "0"]);
        args.AddRange(["-metadata", "title=" + title, "-metadata", "comment=Export aus ClipStudio"]);

        if (options.Format == ExportFormat.Mp4)
        {
            args.AddRange(["-c:v", "copy", "-c:a", "aac", "-b:a", $"{Math.Clamp(options.AudioBitrateKbps, 96, 320)}k", "-movflags", "+faststart", "-f", "mp4", tempPath]);
        }
        else
        {
            args.AddRange(["-c:v", "copy", "-c:a", "libopus", "-b:a", $"{Math.Clamp(options.AudioBitrateKbps, 64, 320)}k", "-f", "matroska", tempPath]);
        }

        try
        {
            await ClipFinalizer.RunFfmpegAsync(ffmpegPath, args, "Clip exportieren").ConfigureAwait(false);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) throw new InvalidOperationException("Export fehlgeschlagen (keine Ausgabedatei).");
            File.Move(tempPath, outPath, overwrite: true);
            return outPath;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* egal */ }
            throw;
        }
    }
}
