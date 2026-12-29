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

/// <summary>Audio-Only-Exportformate für Soundboards (WAV/FLAC verlustfrei, MP3/OGG/M4A komprimiert).</summary>
public enum AudioExportFormat
{
    Wav,
    Mp3,
    Ogg,
    Flac,
    M4a
}

public sealed class AudioExportOptions
{
    public string OutputDirectory { get; init; } = string.Empty;
    public AudioExportFormat Format { get; init; } = AudioExportFormat.Wav;
    public List<ExportAudioTrack> AudioTracks { get; init; } = [];
    /// <summary>Startzeit in Sekunden (0 = Clip-Anfang).</summary>
    public double StartSeconds { get; init; }
    /// <summary>Endzeit in Sekunden; null = bis zum Clip-Ende.</summary>
    public double? EndSeconds { get; init; }
    public int BitrateKbps { get; init; } = 192;
}

/// <summary>
/// Exportiert einen Bibliotheks-Clip (Master-MKV) mit neu gemischten Audiospuren.
/// Video wird per Stream-Copy übernommen (kein Neuencodieren), nur Audio wird neu gemischt/encodiert.
/// Zusätzlich: Audio-Only-Export (Soundboard) mit Zeitbereich.
/// </summary>
public static class ExportService
{
    private static string BuildMixFilter(List<ExportAudioTrack> activeAudio)
    {
        if (activeAudio.Count == 1)
        {
            var t = activeAudio[0];
            return $"[0:a:{t.StreamIndex}]volume={t.Gain.ToString("0.###", CultureInfo.InvariantCulture)},alimiter=limit=0.98[aout]";
        }
        var parts = new List<string>();
        for (int i = 0; i < activeAudio.Count; i++)
        {
            var t = activeAudio[i];
            parts.Add($"[0:a:{t.StreamIndex}]volume={t.Gain.ToString("0.###", CultureInfo.InvariantCulture)}[a{i}]");
        }
        string labels = string.Concat(Enumerable.Range(0, activeAudio.Count).Select(i => $"[a{i}]"));
        parts.Add($"{labels}amix=inputs={activeAudio.Count}:normalize=0:dropout_transition=0,alimiter=limit=0.98[aout]");
        return string.Join(";", parts);
    }

    public static string AudioExtension(AudioExportFormat format) => format switch
    {
        AudioExportFormat.Wav => ".wav",
        AudioExportFormat.Mp3 => ".mp3",
        AudioExportFormat.Ogg => ".ogg",
        AudioExportFormat.Flac => ".flac",
        _ => ".m4a"
    };

    /// <summary>
    /// Exportiert nur den Audio-Mix (Soundboard): Format WAV/MP3/OGG/FLAC/M4A, optional auf einen Zeitbereich
    /// [StartSeconds, EndSeconds] zugeschnitten. Dateiname: Titel_kurzID.ext im Zielordner.
    /// </summary>
    public static async Task<string> ExportAudioOnlyAsync(string ffmpegPath, string sourceMkvPath, string title, string clipId, AudioExportOptions options, string? inputHeaders = null)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException("FFmpeg was not found.");
        if (!CloudMediaInput.IsHttpUrl(sourceMkvPath) && !File.Exists(sourceMkvPath)) throw new FileNotFoundException("Source clip not found.", sourceMkvPath);
        string outDir = string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : options.OutputDirectory;
        Directory.CreateDirectory(outDir);

        var activeAudio = options.AudioTracks.Where(t => t.Enabled && t.Gain > 0.0001).ToList();
        if (activeAudio.Count == 0) throw new InvalidOperationException("At least one audio track must be enabled.");

        double start = Math.Max(0, options.StartSeconds);
        double? length = null;
        if (options.EndSeconds.HasValue)
        {
            double len = options.EndSeconds.Value - start;
            if (len < 0.05) throw new ArgumentException("The selected range is empty.");
            length = len;
        }

        string ext = AudioExtension(options.Format);
        string baseName = ClipNaming.SanitizeTitle(string.IsNullOrWhiteSpace(title) ? "Clip" : title, 60) + "_" + ClipNaming.ShortId(clipId) + ext;
        string outPath = ClipNaming.GetUniqueFilePath(outDir, baseName);
        string tempPath = Path.Combine(outDir, "." + Path.GetFileName(outPath) + ".tmp" + ext);

        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin" };
        if (start > 0.0005)
        {
            args.Add("-ss");
            args.Add(start.ToString("0.###", CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrEmpty(inputHeaders)) args.AddRange(["-headers", inputHeaders]);
        CloudMediaInput.AppendTlsVerify(args, sourceMkvPath);
        args.AddRange(["-i", sourceMkvPath]);
        if (length.HasValue)
        {
            args.Add("-t");
            args.Add(length.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }
        args.AddRange(["-filter_complex", BuildMixFilter(activeAudio), "-map", "[aout]", "-vn", "-sn", "-dn"]);

        int kbps = Math.Clamp(options.BitrateKbps, 64, 320);
        switch (options.Format)
        {
            case AudioExportFormat.Wav:
                args.AddRange(["-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", "-f", "wav"]);
                break;
            case AudioExportFormat.Flac:
                args.AddRange(["-c:a", "flac", "-ar", "48000", "-ac", "2", "-f", "flac"]);
                break;
            case AudioExportFormat.Mp3:
                args.AddRange(["-c:a", "libmp3lame", "-b:a", $"{kbps}k", "-ar", "48000", "-ac", "2", "-f", "mp3"]);
                break;
            case AudioExportFormat.Ogg:
                args.AddRange(["-c:a", "libopus", "-b:a", $"{kbps}k", "-ar", "48000", "-ac", "2", "-f", "ogg"]);
                break;
            default:
                args.AddRange(["-c:a", "aac", "-b:a", $"{kbps}k", "-ar", "48000", "-ac", "2", "-movflags", "+faststart", "-f", "ipod"]);
                break;
        }
        args.Add(tempPath);

        try
        {
            await ClipFinalizer.RunFfmpegAsync(ffmpegPath, args, "Exporting audio").ConfigureAwait(false);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) throw new InvalidOperationException("Export failed (no output file).");
            File.Move(tempPath, outPath, overwrite: true);
            return outPath;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore */ }
            throw;
        }
    }

    public static async Task<string> ExportAsync(string ffmpegPath, string sourceMkvPath, string title, DateTimeOffset recordedAtLocal, string clipId, ExportOptions options, string? inputHeaders = null)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException("FFmpeg was not found.");
        if (!CloudMediaInput.IsHttpUrl(sourceMkvPath) && !File.Exists(sourceMkvPath)) throw new FileNotFoundException("Source clip not found.", sourceMkvPath);
        string outDir = string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : options.OutputDirectory;
        Directory.CreateDirectory(outDir);

        var activeAudio = options.AudioTracks.Where(t => t.Enabled && t.Gain > 0.0001).ToList();
        if (activeAudio.Count == 0) throw new InvalidOperationException("At least one audio track must be enabled.");

        string ext = options.Format == ExportFormat.Mp4 ? ".mp4" : ".mkv";
        string fileName = ClipNaming.BuildFileName(recordedAtLocal, title, clipId, ext);
        string outPath = ClipNaming.GetUniqueFilePath(outDir, fileName);
        string tempPath = Path.Combine(outDir, "." + Path.GetFileName(outPath) + ".tmp" + ext);

        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin"
        };
        if (!string.IsNullOrEmpty(inputHeaders)) args.AddRange(["-headers", inputHeaders]);
        CloudMediaInput.AppendTlsVerify(args, sourceMkvPath);
        args.AddRange(["-i", sourceMkvPath]);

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
        args.AddRange(["-metadata", "title=" + title, "-metadata", "comment=Exported with ClipStudio"]);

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
            await ClipFinalizer.RunFfmpegAsync(ffmpegPath, args, "Exporting clip").ConfigureAwait(false);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) throw new InvalidOperationException("Export failed (no output file).");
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
