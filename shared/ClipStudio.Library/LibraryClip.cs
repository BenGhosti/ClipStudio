using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipStudio.Core;

/// <summary>Ein Eintrag der Bibliothek (abgeleitet aus den Tags der Master-MKV).</summary>
public sealed class LibraryClip
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset RecordedAtUtc { get; set; }
    public int RecordedOffsetMinutes { get; set; }
    public double DurationSeconds { get; set; }
    public string Mode { get; set; } = "replay";
    public string Source { get; set; } = "clipstudio";
    public string Monitors { get; set; } = string.Empty;
    public int VideoTracks { get; set; }
    public int AudioTracks { get; set; }
    public string VideoTitles { get; set; } = string.Empty;
    public string AudioTitles { get; set; } = string.Empty;
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public string Encoder { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public double BitrateMbps { get; set; }
    public long SizeBytes { get; set; }
    public long MtimeUtcTicks { get; set; }
    public string? MedalSourceId { get; set; }
    public string? OriginalFileName { get; set; }
    public string? OriginalPath { get; set; }
    public string ExtraJson { get; set; } = "{}";

    // Local library bookkeeping (desktop DB only).
    /// <summary>SHA-256 of the verified uploaded bytes (empty/unknown until uploaded and confirmed).</summary>
    public string? Sha256 { get; set; }
    /// <summary>Pinned clips are never evicted by the local retention policy.</summary>
    public bool Pinned { get; set; }
    /// <summary>User category (folder-like grouping, stored as CLIPSTUDIO_CATEGORY tag).</summary>
    public string Category { get; set; } = string.Empty;
    /// <summary>Comma-separated user tags (stored as CLIPSTUDIO_TAGS tag).</summary>
    public string Tags { get; set; } = string.Empty;
    /// <summary>Hidden clips stay out of the normal gallery and only appear in the Hidden clips view.</summary>
    public bool Hidden { get; set; }

    // Two-medium cloud view state (not persisted in the local DB).
    [System.Text.Json.Serialization.JsonIgnore] public bool IsCloud { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsCloudOnly { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool CloudTombstone { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool PendingUpload { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? PendingState { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? CloudUpdatedAt { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? CloudSha256 { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? DeviceName { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? CloudError { get; set; }
    /// <summary>True when this replica exists on this PC's local library (not a cloud-only entry).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsLocal => !IsCloudOnly && !string.IsNullOrEmpty(FilePath);

    public DateTimeOffset RecordedAtLocal => RecordedAtUtc.ToOffset(TimeSpan.FromMinutes(RecordedOffsetMinutes));

    public string[] GetVideoTitleList() => SplitTitles(VideoTitles);
    public string[] GetAudioTitleList() => SplitTitles(AudioTitles);

    public static string JoinTitles(IEnumerable<string> titles) => string.Join("\u001F", titles.Where(t => !string.IsNullOrWhiteSpace(t)));
    public static string[] SplitTitles(string? joined) => string.IsNullOrEmpty(joined) ? [] : joined.Split('\u001F', StringSplitOptions.RemoveEmptyEntries);

    public string SourceLabel => Source switch
    {
        "medal" => "Medal Import",
        "clipstudio" => "ClipStudio",
        "external" => "External",
        _ => Source
    };

    public string ModeLabel => Mode switch
    {
        "replay" => "Clip Buffer",
        "continuous" => "Continuous Recording",
        "import" => "Import",
        "external" => "External",
        _ => Mode
    };

    public string TracksLabel
    {
        get
        {
            var parts = new List<string>();
            if (VideoTracks > 0) parts.Add(VideoTracks == 1 ? "1 Video" : $"{VideoTracks} Videos");
            if (AudioTracks > 0) parts.Add(AudioTracks == 1 ? "1 Audio" : $"{AudioTracks} Audio");
            return string.Join(" · ", parts);
        }
    }

    public string ResolutionLabel => Width > 0 && Height > 0 ? $"{Width}×{Height}" + (Fps > 0 ? $" @ {Fps:0.#} fps" : "") : "";
}

/// <summary>Liest MKV-Metadaten über ffprobe und schreibt Titel-Tags per Remux (Stream-Copy) zurück.</summary>
public static class MkvProbe
{
    public static async Task<LibraryClip?> ProbeAsync(string ffprobePath, string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath)) throw new InvalidOperationException("ffprobe was not found.");
        if (!File.Exists(filePath)) return null;
        var fi = new FileInfo(filePath);

        var psi = new ProcessStartInfo(ffprobePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in new[]
                 {
                     "-v", "error", "-show_entries",
                     "format=duration,size,bit_rate:format_tags:stream=index,codec_type,codec_name,width,height,avg_frame_rate,channels:stream_tags=title",
                     "-of", "json", filePath
                 }) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("ffprobe could not be started.");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* egal */ }
            if (ct.IsCancellationRequested) throw;
            return null;
        }
        string json = await outTask.ConfigureAwait(false);
        _ = await errTask.ConfigureAwait(false);
        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("tags", out var ftags) && ftags.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in ftags.EnumerateObject()) tags[p.Name] = p.Value.GetString() ?? string.Empty;
            }

            double duration = 0, bitrate = 0, fps = 0;
            if (root.TryGetProperty("format", out fmt))
            {
                if (fmt.TryGetProperty("duration", out var d) && double.TryParse(d.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double dv)) duration = dv;
                if (fmt.TryGetProperty("bit_rate", out var b) && double.TryParse(b.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double bv)) bitrate = bv / 1_000_000.0;
            }

            var videoTitles = new List<string>();
            var audioTitles = new List<string>();
            string videoCodec = "", audioCodec = "";
            int width = 0, height = 0;
            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in streams.EnumerateArray())
                {
                    string type = s.TryGetProperty("codec_type", out var ct2) ? ct2.GetString() ?? "" : "";
                    string codec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                    string title = "";
                    if (s.TryGetProperty("tags", out var st) && st.ValueKind == JsonValueKind.Object && st.TryGetProperty("title", out var tt))
                        title = tt.GetString() ?? "";
                    if (type == "video")
                    {
                        videoTitles.Add(string.IsNullOrWhiteSpace(title) ? $"Video {videoTitles.Count + 1}" : title);
                        if (videoCodec.Length == 0)
                        {
                            videoCodec = codec;
                            if (s.TryGetProperty("width", out var wp) && wp.TryGetInt32(out int wv)) width = wv;
                            if (s.TryGetProperty("height", out var hp) && hp.TryGetInt32(out int hv)) height = hv;
                            if (s.TryGetProperty("avg_frame_rate", out var fr) && TryParseFraction(fr.GetString(), out double fv)) fps = fv;
                        }
                    }
                    else if (type == "audio")
                    {
                        audioTitles.Add(string.IsNullOrWhiteSpace(title) ? (audioTitles.Count == 0 ? "Mix" : $"Audio {audioTitles.Count + 1}") : title);
                        if (audioCodec.Length == 0) audioCodec = codec;
                    }
                }
            }

            string id = GetTag(tags, "CLIPSTUDIO_ID");
            if (string.IsNullOrWhiteSpace(id)) id = "ext-" + FallbackId(fi);
            string title2 = GetTag(tags, "title");
            if (string.IsNullOrWhiteSpace(title2)) title2 = GetTag(tags, "CLIPSTUDIO_TITLE");
            if (string.IsNullOrWhiteSpace(title2)) title2 = Path.GetFileNameWithoutExtension(filePath);

            DateTimeOffset recordedUtc = fi.LastWriteTimeUtc;
            string recAt = GetTag(tags, "RECORDED_AT");
            if (string.IsNullOrWhiteSpace(recAt)) recAt = GetTag(tags, "DATE");
            if (string.IsNullOrWhiteSpace(recAt)) recAt = GetTag(tags, "creation_time");
            if (!string.IsNullOrWhiteSpace(recAt) && DateTimeOffset.TryParse(recAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                recordedUtc = parsed.ToUniversalTime();

            int offsetMinutes = (int)Math.Round(TimeZoneInfo.Local.GetUtcOffset(recordedUtc).TotalMinutes);
            string localStr = GetTag(tags, "RECORDED_AT_LOCAL");
            if (!string.IsNullOrWhiteSpace(localStr) && DateTimeOffset.TryParse(localStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedLocal))
                offsetMinutes = (int)parsedLocal.Offset.TotalMinutes;
            else if (!string.IsNullOrWhiteSpace(GetTag(tags, "TIMEZONE_OFFSET_MIN")) && int.TryParse(GetTag(tags, "TIMEZONE_OFFSET_MIN"), out int om))
                offsetMinutes = om;

            if (duration <= 0 && double.TryParse(GetTag(tags, "CLIPSTUDIO_DURATION"), NumberStyles.Any, CultureInfo.InvariantCulture, out double td)) duration = td;
            string mode = GetTag(tags, "CLIPSTUDIO_MODE");
            if (string.IsNullOrWhiteSpace(mode)) mode = "external";
            string source = GetTag(tags, "CLIPSTUDIO_SOURCE");
            if (string.IsNullOrWhiteSpace(source)) source = id.StartsWith("ext-", StringComparison.Ordinal) ? "external" : "clipstudio";

            var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in tags) extra[kv.Key] = kv.Value;

            return new LibraryClip
            {
                Id = id,
                FileName = fi.Name,
                FilePath = fi.FullName,
                Title = title2,
                RecordedAtUtc = recordedUtc,
                RecordedOffsetMinutes = offsetMinutes,
                DurationSeconds = duration,
                Mode = mode,
                Source = source,
                Monitors = GetTag(tags, "CLIPSTUDIO_MONITORS"),
                VideoTracks = videoTitles.Count,
                AudioTracks = audioTitles.Count,
                VideoTitles = LibraryClip.JoinTitles(videoTitles),
                AudioTitles = LibraryClip.JoinTitles(audioTitles),
                VideoCodec = videoCodec,
                AudioCodec = audioCodec,
                Encoder = GetTag(tags, "CLIPSTUDIO_ENCODER"),
                Width = width,
                Height = height,
                Fps = fps,
                BitrateMbps = bitrate,
                SizeBytes = fi.Length,
                MtimeUtcTicks = fi.LastWriteTimeUtc.Ticks,
                MedalSourceId = NullIfEmpty(GetTag(tags, "MEDAL_SOURCE_ID")),
                OriginalFileName = NullIfEmpty(GetTag(tags, "MEDAL_ORIGINAL_FILENAME")),
                OriginalPath = NullIfEmpty(GetTag(tags, "MEDAL_ORIGINAL_PATH")),
                Category = GetTag(tags, "CLIPSTUDIO_CATEGORY").Trim(),
                Tags = GetTag(tags, "CLIPSTUDIO_TAGS").Trim(),
                Hidden = GetTag(tags, "CLIPSTUDIO_HIDDEN") is "1" or "true" or "True" or "TRUE",
                ExtraJson = JsonSerializer.Serialize(extra)
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("MKV could not be read: " + filePath + " (" + ex.Message + ")");
            return null;
        }
    }

    /// <summary>
    /// Liest die rohen Titel-Tags aller Audiospuren (leerer String, wenn eine Spur keinen Titel hat) – z. B. um bei
    /// Medal-Multi-Track-Clips (Game / Microphone / Discord) die Spurnamen beim Import zu erhalten.
    /// </summary>
    public static async Task<List<string>> ProbeAudioStreamTitlesAsync(string ffprobePath, string filePath, CancellationToken ct = default)
    {
        var titles = new List<string>();
        if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath) || !File.Exists(filePath)) return titles;
        try
        {
            var psi = new ProcessStartInfo(ffprobePath)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            // MP4 speichert "-metadata:s:a:N title=…" als Tag "name"; MKV als "title". Beides abfragen.
            foreach (var a in new[] { "-v", "error", "-select_streams", "a", "-show_entries", "stream=index:stream_tags=title,name,handler_name", "-of", "json", filePath }) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return titles;
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return titles;
            }
            string json = await outTask.ConfigureAwait(false);
            _ = await errTask.ConfigureAwait(false);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) return titles;
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("streams", out var streams)) return titles;
            foreach (var s in streams.EnumerateArray())
            {
                string title = "";
                if (s.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                {
                    string? Str(string key) => tags.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    string? h = Str("handler_name");
                    bool genericHandler = string.IsNullOrWhiteSpace(h) || h.Equals("SoundHandler", StringComparison.OrdinalIgnoreCase) ||
                                          h.Equals("AudioHandler", StringComparison.OrdinalIgnoreCase) || h.StartsWith("GPAC", StringComparison.OrdinalIgnoreCase);
                    title = (Str("title") ?? "").Trim();
                    if (title.Length == 0) title = (Str("name") ?? "").Trim();          // MP4-Trackname (aus -metadata:s:a:N title=…)
                    if (title.Length == 0 && !genericHandler) title = h!.Trim();       // echter Handler-Name (z. B. "Game Audio")
                    if (title.Length == 0) title = (Str("TITLE") ?? Str("NAME") ?? "").Trim();
                }
                titles.Add(title.Trim());
            }
        }
        catch (OperationCanceledException) { /* ignore */ }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Audio stream titles could not be probed: " + filePath + " (" + ex.Message + ")"); }
        return titles;
    }

    private static string GetTag(Dictionary<string, string> tags, string key) => tags.TryGetValue(key, out var v) ? v : string.Empty;
    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static bool TryParseFraction(string? s, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var parts = s.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out double a) &&
            double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double b) && b > 0)
        {
            value = Math.Round(a / b, 3);
            return true;
        }
        return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
    }

    private static string FallbackId(FileInfo fi)
    {
        using var sha = SHA1.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(fi.Name + "|" + fi.Length));
        return Convert.ToHexString(bytes, 0, 9).ToLowerInvariant();
    }
}
