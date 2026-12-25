using System.Globalization;
using System.Text.Json;

namespace ClipStudio.Core;

public sealed class MedalImportOptions
{
    public bool Compress { get; set; }
    public VideoCodecKind Codec { get; set; } = VideoCodecKind.Hevc;
    public EncoderMode EncoderMode { get; set; } = EncoderMode.Auto;
    public QualityPreset Preset { get; set; } = QualityPreset.Balanced;
    public int CustomBitrateMbps { get; set; } = 6;
    public int TargetHeight { get; set; } // 0 = Original (z.B. 1080), 1080, 720
    public int FpsMode { get; set; } // 0 = automatisch (30/60 erhalten), 30, 60
    public int AudioBitrateKbps { get; set; } = 128;
}

public enum MedalImportStatus
{
    Imported,
    Skipped,
    Failed
}

public sealed class MedalImportOutcome
{
    public MedalImportStatus Status { get; init; }
    public LibraryClip? Clip { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class MedalCheckReport
{
    public int Expected { get; init; }
    public int Found { get; init; }
    public int Missing => Expected - Found;
    public List<MedalClipEntry> MissingEntries { get; init; } = [];
}

/// <summary>Importiert einzelne Medal-Clips (Clips/Edits) als Master-MKV in die ClipStudio-Bibliothek.</summary>
public static class MedalImportService
{
    public static async Task<MedalImportOutcome> ImportOneAsync(MedalClipEntry entry, MedalImportOptions options, LibraryService library,
        string ffmpegPath, string ffprobePath, CancellationToken ct = default)
    {
        try
        {
            var existing = library.GetByMedalSourceId(entry.SourceId);
            if (existing != null && File.Exists(existing.FilePath) && new FileInfo(existing.FilePath).Length > 0)
            {
                return new MedalImportOutcome { Status = MedalImportStatus.Skipped, Clip = existing, Message = "bereits importiert" };
            }
            if (!File.Exists(entry.FilePath)) return new MedalImportOutcome { Status = MedalImportStatus.Failed, Message = "Quelldatei fehlt" };
            if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException("FFmpeg wurde nicht gefunden.");
            if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath)) throw new InvalidOperationException("ffprobe wurde nicht gefunden.");

            var src = await MkvProbe.ProbeAsync(ffprobePath, entry.FilePath, ct).ConfigureAwait(false);
            if (src == null) return new MedalImportOutcome { Status = MedalImportStatus.Failed, Message = "Quelldatei konnte nicht gelesen werden" };
            if (src.VideoTracks <= 0) return new MedalImportOutcome { Status = MedalImportStatus.Failed, Message = "Quelldatei enthält keinen Videostream" };

            string clipsDir = library.ClipsDir;
            string clipId = Guid.NewGuid().ToString("N");
            string title = string.IsNullOrWhiteSpace(entry.Title) ? "Medal Clip" : entry.Title.Trim();
            if (title.Length > 100) title = title[..100];
            string fileName = ClipNaming.BuildFileName(entry.RecordedAtLocal, title, clipId);
            string finalPath = ClipNaming.GetUniqueFilePath(clipsDir, fileName);
            string tempPath = Path.Combine(clipsDir, "." + Path.GetFileName(finalPath) + ".tmp.mkv");

            int outW = src.Width, outH = src.Height;
            int outFps = NormalizeFps(src.Fps);
            if (options.Compress)
            {
                if (options.TargetHeight > 0 && outH > options.TargetHeight)
                {
                    outH = options.TargetHeight;
                    outW = Math.Max(2, (int)Math.Round(src.Width * (outH / (double)src.Height) / 2.0) * 2);
                }
                if (options.FpsMode is 30 or 60) outFps = options.FpsMode;
            }
            else
            {
                outW = src.Width; outH = src.Height; outFps = 0; // Original behalten (Stream-Copy)
            }

            var encoder = options.Compress ? EncoderDetector.Resolve(ffmpegPath, options.Codec, options.EncoderMode) : null;
            double bitrate = 0;
            if (options.Compress)
            {
                bitrate = QualityAdvisor.GetBitrateMbps(options.Codec, options.Preset, options.CustomBitrateMbps, outW, outH, outFps);
            }

            var tags = BuildMetadataTags(entry, src, title, clipId, options, encoder?.Name ?? "copy", outW, outH, outFps, bitrate);
            bool audioCopy = true;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var args = BuildFfmpegArgs(entry.FilePath, tempPath, title, options, encoder, audioCopy, outW, outH, outFps, bitrate, tags, outH, src.Height);
                try
                {
                    await ClipFinalizer.RunFfmpegAsync(ffmpegPath, args, "Medal-Clip importieren").ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (attempt == 0 && audioCopy)
                {
                    Log.Warn("Medal-Import mit Audio-Copy fehlgeschlagen – versuche AAC-Fallback: " + ex.Message);
                    audioCopy = false;
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* egal */ }
                }
            }
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) throw new InvalidOperationException("Import hat keine Ausgabedatei erzeugt.");
            File.Move(tempPath, finalPath, overwrite: false);

            var imported = await MkvProbe.ProbeAsync(ffprobePath, finalPath, ct).ConfigureAwait(false);
            if (imported == null) throw new InvalidOperationException("Importierte MKV konnte nicht gelesen werden.");
            imported.FilePath = finalPath;
            library.Upsert(imported);
            return new MedalImportOutcome { Status = MedalImportStatus.Imported, Clip = imported, Message = "importiert" };
        }
        catch (Exception ex)
        {
            Log.Error("Medal-Import fehlgeschlagen: " + entry.FileName, ex);
            return new MedalImportOutcome { Status = MedalImportStatus.Failed, Message = ex.Message };
        }
    }

    private static int NormalizeFps(double fps)
    {
        if (fps <= 0) return 60;
        if (fps >= 45) return 60;
        if (fps >= 24) return 30;
        return Math.Max(15, (int)Math.Round(fps));
    }

    private static Dictionary<string, string> BuildMetadataTags(MedalClipEntry entry, LibraryClip src, string title, string clipId,
        MedalImportOptions options, string encoderName, int outW, int outH, int outFps, double bitrate)
    {
        var utc = entry.RecordedAtUtc;
        string codecTag = options.Compress ? options.Codec switch { VideoCodecKind.H264 => "h264", VideoCodecKind.Hevc => "hevc", _ => "av1" } : "copy";
        var tags = new Dictionary<string, string>
        {
            ["title"] = title,
            ["date"] = utc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["comment"] = "Medal-Import" + (options.Compress ? " (komprimiert)" : " (Remux)"),
            ["CLIPSTUDIO_ID"] = clipId,
            ["CLIPSTUDIO_SCHEMA"] = "1",
            ["RECORDED_AT"] = utc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["RECORDED_AT_LOCAL"] = entry.RecordedAtLocal.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
            ["TIMEZONE_OFFSET_MIN"] = entry.RecordedOffsetMinutes.ToString(CultureInfo.InvariantCulture),
            ["CLIPSTUDIO_DURATION"] = (src.DurationSeconds > 0 ? src.DurationSeconds : entry.MetaDuration).ToString("0.000", CultureInfo.InvariantCulture),
            ["CLIPSTUDIO_MODE"] = "import",
            ["CLIPSTUDIO_SOURCE"] = "medal",
            ["CLIPSTUDIO_VIDEO_TRACKS"] = "1",
            ["CLIPSTUDIO_MONITORS"] = "",
            ["CLIPSTUDIO_VIDEO"] = options.Compress ? $"{codecTag} {outW}x{outH}@{outFps}" : $"copy {src.Width}x{src.Height}",
            ["CLIPSTUDIO_ENCODER"] = encoderName,
            ["CLIPSTUDIO_AUDIO"] = "copy",
            ["CLIPSTUDIO_AUDIO_TRACKS"] = src.AudioTracks > 0 ? "1" : "0",
            ["MEDAL_SOURCE_ID"] = entry.SourceId,
            ["MEDAL_ORIGINAL_FILENAME"] = entry.FileName,
            ["MEDAL_ORIGINAL_PATH"] = entry.RelativePath,
            ["MEDAL_ORIGINAL_SIZE"] = entry.SizeBytes.ToString(CultureInfo.InvariantCulture),
            ["MEDAL_KIND"] = entry.SourceKind
        };
        if (!string.IsNullOrWhiteSpace(entry.MedalUuid)) tags["MEDAL_UUID"] = entry.MedalUuid!;
        if (!string.IsNullOrWhiteSpace(entry.MedalClipId)) tags["MEDAL_CLIP_ID"] = entry.MedalClipId!;
        if (entry.MetaBitrateMbps > 0) tags["MEDAL_ORIGINAL_BITRATE"] = entry.MetaBitrateMbps.ToString("0.0", CultureInfo.InvariantCulture);
        tags["MEDAL_REENCODED"] = options.Compress ? "1" : "0";
        if (options.Compress) tags["MEDAL_TARGET_BITRATE"] = bitrate.ToString("0.0", CultureInfo.InvariantCulture);
        return tags;
    }

    private static List<string> BuildFfmpegArgs(string input, string output, string title, MedalImportOptions options, EncoderChoice? encoder,
        bool audioCopy, int outW, int outH, int outFps, double bitrate, Dictionary<string, string> tags, int targetHeight, int srcHeight)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-i", input };
        args.AddRange(["-map", "0:v:0"]);
        if (tags.TryGetValue("CLIPSTUDIO_AUDIO_TRACKS", out var at) && at != "0") args.AddRange(["-map", "0:a:0?"]);

        if (!options.Compress)
        {
            args.AddRange(["-c", "copy"]);
        }
        else
        {
            var (fps, gop) = (Math.Max(15, outFps), Math.Max(1, 2) * Math.Max(15, outFps));
            int kbps = Math.Max(300, (int)Math.Round(bitrate * 1000));
            int maxKbps = (int)Math.Round(kbps * 1.3);
            int bufKbps = kbps * 2;
            // Filter: bei Downscale skalieren, fps fest, yuv420p
            string vf = (outW != 0 && outH != 0 ? $"scale={outW}:{outH}:flags=bicubic," : "") + $"fps={fps},format=yuv420p";
            args.AddRange(["-vf", vf, "-fps_mode", "cfr"]);

            string enc = encoder?.Name ?? "libx264";
            string qualityName = options.Preset switch { QualityPreset.SpaceSaving => "speed", QualityPreset.High => "quality", _ => "balanced" };
            if (enc.EndsWith("_amf", StringComparison.OrdinalIgnoreCase))
            {
                args.AddRange(["-c:v", enc]);
                if (!enc.StartsWith("av1_", StringComparison.OrdinalIgnoreCase)) args.AddRange(["-quality", qualityName]);
                args.AddRange(["-rc", "cbr", "-b:v", $"{kbps}k", "-minrate", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{bufKbps}k", "-bf", "0", "-g", gop.ToString()]);
            }
            else if (enc.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase))
            {
                args.AddRange(["-c:v", enc, "-preset", "p4", "-rc", "cbr", "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-bf", "0"]);
            }
            else if (enc.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase))
            {
                args.AddRange(["-c:v", enc, "-preset", "veryfast", "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-bf", "0"]);
            }
            else if (enc == "libx264")
            {
                args.AddRange(["-c:v", enc, "-preset", "medium", "-b:v", $"{kbps}k", "-maxrate", $"{maxKbps}k", "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-pix_fmt", "yuv420p"]);
            }
            else if (enc == "libx265")
            {
                args.AddRange(["-c:v", enc, "-preset", "fast", "-b:v", $"{kbps}k", "-maxrate", $"{maxKbps}k", "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-pix_fmt", "yuv420p"]);
            }
            else if (enc == "libsvtav1")
            {
                args.AddRange(["-c:v", enc, "-preset", "8", "-b:v", $"{kbps}k", "-g", gop.ToString(), "-pix_fmt", "yuv420p"]);
            }
            else
            {
                args.AddRange(["-c:v", enc, "-b:v", $"{kbps}k", "-maxrate", $"{maxKbps}k", "-bufsize", $"{bufKbps}k", "-g", gop.ToString()]);
            }
        }

        if (tags.TryGetValue("CLIPSTUDIO_AUDIO_TRACKS", out var at2) && at2 != "0")
        {
            if (audioCopy) args.AddRange(["-c:a", "copy"]);
            else args.AddRange(["-c:a", "aac", "-b:a", $"{Math.Clamp(options.AudioBitrateKbps, 64, 320)}k"]);
        }

        args.AddRange(["-map_metadata", "-1", "-map_chapters", "-1", "-max_muxing_queue_size", "4096"]);
        args.AddRange(["-metadata:s:v:0", "title=Video", "-metadata:s:v:0", "handler_name=Video", "-metadata:s:v:0", "language=deu"]);
        if (tags.TryGetValue("CLIPSTUDIO_AUDIO_TRACKS", out var at3) && at3 != "0")
            args.AddRange(["-metadata:s:a:0", "title=Mix", "-metadata:s:a:0", "handler_name=Mix", "-metadata:s:a:0", "language=deu"]);

        foreach (var kv in tags)
        {
            string val = (kv.Value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            args.AddRange(["-metadata", $"{kv.Key}={val}"]);
        }
        args.AddRange(["-f", "matroska", output]);
        return args;
    }

    public static async Task<MedalCheckReport> CheckAsync(MedalInventory inventory, LibraryService library, CancellationToken ct = default)
    {
        try { await library.SyncAsync(null, ct).ConfigureAwait(false); } catch (Exception ex) { Log.Warn("Bibliotheks-Sync beim Medal-Checkup fehlgeschlagen", ex); }
        var missing = new List<MedalClipEntry>();
        int found = 0;
        var byMedal = new Dictionary<string, LibraryClip>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in library.GetAll())
        {
            if (!string.IsNullOrWhiteSpace(c.MedalSourceId)) byMedal[c.MedalSourceId!] = c;
        }
        foreach (var e in inventory.Entries)
        {
            if (byMedal.TryGetValue(e.SourceId, out var clip) && File.Exists(clip.FilePath) && clip.SizeBytes > 0 && clip.VideoTracks > 0)
            {
                found++;
            }
            else
            {
                missing.Add(e);
            }
            ct.ThrowIfCancellationRequested();
        }
        return new MedalCheckReport { Expected = inventory.Entries.Count, Found = found, MissingEntries = missing };
    }
}
