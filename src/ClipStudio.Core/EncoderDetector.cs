using System.Diagnostics;
using System.Text.Json;

namespace ClipStudio.Core;

public sealed class EncoderChoice
{
    public VideoCodecKind Codec { get; init; }
    public string Name { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool Hardware { get; init; }
}

/// <summary>
/// Erkennt zur Laufzeit, welche FFmpeg-Encoder auf der aktuellen Hardware funktionieren
/// (AMF, NVENC, QSV oder Software) und wählt den passenden Encoder. Nichts ist fest verdrahtet.
/// </summary>
public static class EncoderDetector
{
    private sealed class CacheFile
    {
        public string Key { get; set; } = string.Empty;
        public Dictionary<string, bool> Available { get; set; } = new();
        public DateTime CheckedAt { get; set; }
    }

    private static readonly object Gate = new();
    private static string? _cacheKey;
    private static Dictionary<string, bool>? _available;

    public static IReadOnlyList<EncoderChoice> Candidates(VideoCodecKind codec)
    {
        return codec switch
        {
            VideoCodecKind.H264 =>
            [
                new() { Codec = codec, Name = "h264_amf", DisplayName = "AMD AMF H.264", Hardware = true },
                new() { Codec = codec, Name = "h264_nvenc", DisplayName = "NVIDIA NVENC H.264", Hardware = true },
                new() { Codec = codec, Name = "h264_qsv", DisplayName = "Intel QSV H.264", Hardware = true },
                new() { Codec = codec, Name = "libx264", DisplayName = "Software x264", Hardware = false }
            ],
            VideoCodecKind.Hevc =>
            [
                new() { Codec = codec, Name = "hevc_amf", DisplayName = "AMD AMF HEVC", Hardware = true },
                new() { Codec = codec, Name = "hevc_nvenc", DisplayName = "NVIDIA NVENC HEVC", Hardware = true },
                new() { Codec = codec, Name = "hevc_qsv", DisplayName = "Intel QSV HEVC", Hardware = true },
                new() { Codec = codec, Name = "libx265", DisplayName = "Software x265", Hardware = false }
            ],
            VideoCodecKind.Av1 =>
            [
                new() { Codec = codec, Name = "av1_amf", DisplayName = "AMD AMF AV1", Hardware = true },
                new() { Codec = codec, Name = "av1_nvenc", DisplayName = "NVIDIA NVENC AV1", Hardware = true },
                new() { Codec = codec, Name = "av1_qsv", DisplayName = "Intel QSV AV1", Hardware = true },
                new() { Codec = codec, Name = "libsvtav1", DisplayName = "Software SVT-AV1", Hardware = false }
            ],
            _ => []
        };
    }

    public static string DisplayName(string encoderName)
    {
        foreach (var codec in Enum.GetValues<VideoCodecKind>())
        {
            foreach (var c in Candidates(codec))
            {
                if (string.Equals(c.Name, encoderName, StringComparison.OrdinalIgnoreCase)) return c.DisplayName;
            }
        }
        return encoderName;
    }

    /// <summary>Testet (mit Cache) alle Encoder und liefert die verfügbaren zurück.</summary>
    public static List<EncoderChoice> GetAvailable(string ffmpegPath, bool forceRefresh = false)
    {
        EnsureAvailability(ffmpegPath, forceRefresh);
        var result = new List<EncoderChoice>();
        lock (Gate)
        {
            foreach (var codec in Enum.GetValues<VideoCodecKind>())
            {
                foreach (var c in Candidates(codec))
                {
                    if (_available != null && _available.TryGetValue(c.Name, out bool ok) && ok) result.Add(c);
                }
            }
        }
        return result;
    }

    public static bool IsAvailable(string ffmpegPath, string encoderName)
    {
        EnsureAvailability(ffmpegPath, false);
        lock (Gate)
        {
            return _available != null && _available.TryGetValue(encoderName, out bool ok) && ok;
        }
    }

    public static EncoderChoice Resolve(string ffmpegPath, VideoCodecKind codec, EncoderMode mode, bool forceRefresh = false)
    {
        EnsureAvailability(ffmpegPath, forceRefresh);
        var candidates = Candidates(codec);
        lock (Gate)
        {
            bool Avail(EncoderChoice c) => _available != null && _available.TryGetValue(c.Name, out bool ok) && ok;

            if (mode == EncoderMode.Software)
            {
                var sw = candidates.FirstOrDefault(c => !c.Hardware && Avail(c));
                if (sw != null) return sw;
                throw new NotSupportedException("Kein Software-Encoder für " + QualityAdvisor.CodecDisplayName(codec) + " verfügbar.");
            }
            if (mode == EncoderMode.Hardware)
            {
                var hw = candidates.FirstOrDefault(c => c.Hardware && Avail(c));
                if (hw != null) return hw;
                throw new NotSupportedException("Kein Hardware-Encoder für " + QualityAdvisor.CodecDisplayName(codec) + " verfügbar. Bitte Auto oder Software wählen.");
            }
            // Auto: erster verfügbarer (Hardware zuerst, danach Software)
            var any = candidates.FirstOrDefault(Avail);
            if (any != null) return any;
            throw new NotSupportedException("Kein funktionierender Encoder für " + QualityAdvisor.CodecDisplayName(codec) + " gefunden.");
        }
    }

    private static string BuildCacheKey(string ffmpegPath)
    {
        try
        {
            var fi = new FileInfo(ffmpegPath);
            return $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return ffmpegPath + "|?";
        }
    }

    private static string CachePath => Path.Combine(AppPaths.DataDir, "config", "encoders.json");

    private static void EnsureAvailability(string ffmpegPath, bool forceRefresh)
    {
        string key = BuildCacheKey(ffmpegPath);
        lock (Gate)
        {
            if (!forceRefresh && _available != null && _cacheKey == key) return;
        }

        Dictionary<string, bool>? loaded = null;
        if (!forceRefresh)
        {
            try
            {
                if (File.Exists(CachePath))
                {
                    var cache = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath));
                    if (cache != null && cache.Key == key && cache.Available.Count > 0) loaded = cache.Available;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Encoder-Cache konnte nicht gelesen werden", ex);
            }
        }

        if (loaded == null)
        {
            var all = Enum.GetValues<VideoCodecKind>().SelectMany(Candidates).Select(c => c.Name).Distinct().ToList();
            var results = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = 4 }, name =>
            {
                results[name] = TestEncoder(ffmpegPath, name);
            });
            loaded = new Dictionary<string, bool>();
            foreach (var name in all)
            {
                bool ok = results.TryGetValue(name, out bool v) && v;
                loaded[name] = ok;
                Log.Info($"Encoder-Test {name}: {(ok ? "OK" : "nicht verfügbar")}");
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                var cache = new CacheFile { Key = key, Available = loaded, CheckedAt = DateTime.UtcNow };
                File.WriteAllText(CachePath, JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Log.Warn("Encoder-Cache konnte nicht gespeichert werden", ex);
            }
        }

        lock (Gate)
        {
            _cacheKey = key;
            _available = loaded;
        }
    }

    public static bool TestEncoder(string ffmpegPath, string encoderName, int timeoutMs = 8000)
    {
        try
        {
            var psi = new ProcessStartInfo(ffmpegPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i", "color=c=black:s=256x144:r=30",
                         "-frames:v", "5", "-pix_fmt", "yuv420p", "-c:v", encoderName, "-f", "null", "-"
                     })
            {
                psi.ArgumentList.Add(a);
            }
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            var errTask = proc.StandardError.ReadToEndAsync();
            var outTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* egal */ }
                return false;
            }
            Task.WaitAll([errTask, outTask], 1500);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
