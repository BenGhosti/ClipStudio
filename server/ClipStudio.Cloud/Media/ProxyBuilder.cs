using System.Globalization;
using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Storage;
using ClipStudio.Core;

namespace ClipStudio.Cloud.Media;

/// <summary>
/// Builds browser-friendly MP4 proxies (H.264/AAC, faststart) with a fallback chain:
/// stream copy for H.264 + AAC/MP3, NVENC (GPU decode, then CPU decode), and finally libx264 on the CPU.
/// </summary>
public sealed class ProxyBuilder
{
    private readonly ClipRepository _clips;
    private readonly ClipStore _store;
    private readonly MediaTools _media;
    private readonly CloudOptions _options;
    private readonly ILogger<ProxyBuilder> _log;

    public ProxyBuilder(ClipRepository clips, ClipStore store, MediaTools media, CloudOptions options, ILogger<ProxyBuilder> log)
    {
        _clips = clips;
        _store = store;
        _media = media;
        _options = options;
        _log = log;
    }

    public async Task<bool> BuildAsync(string clipId, int vt, int at, int version, CancellationToken ct)
    {
        var clip = _clips.Get(clipId);
        if (clip == null || clip.IsDeleted || clip.Version != version) return false;
        string input = _store.ClipPath(clipId);
        if (!File.Exists(input))
        {
            _clips.FailProxy(clipId, vt, at, "clip file missing");
            return false;
        }

        _clips.SetProxyRunning(clipId, vt, at, CloudTime.NowIso());
        string outPath = _store.ProxyPath(clipId, vt, at, version);
        string tmp = outPath + ".tmp.mp4";
        Directory.CreateDirectory(_store.ProxiesDir);
        ClipStore.TryDeleteFile(tmp);

        bool hasAudio = at >= 0 && at < clip.AudioTracks;
        string videoCodec = (clip.VideoCodec ?? string.Empty).ToLowerInvariant();
        string audioCodec = (clip.AudioCodec ?? string.Empty).ToLowerInvariant();
        bool canCopy = videoCodec == "h264" && (!hasAudio || audioCodec is "aac" or "mp3");

        try
        {
            if (canCopy)
            {
                var copyArgs = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-i", input, "-map", $"0:v:{vt}" };
                if (hasAudio) copyArgs.AddRange(["-map", $"0:a:{at}"]);
                copyArgs.AddRange(["-c", "copy", "-movflags", "+faststart", "-f", "mp4", tmp]);
                var copy = await FfmpegRunner.RunAsync(_media.FfmpegPath, copyArgs, TimeSpan.FromMinutes(15), ct).ConfigureAwait(false);
                if (copy.Success && File.Exists(tmp) && new FileInfo(tmp).Length > 0)
                {
                    Finish(clipId, vt, at, version, tmp, outPath, "copy");
                    return true;
                }
                _log.LogInformation("Proxy copy remux not possible for {ClipId} ({Error}); transcoding.", clipId, Tail(copy.StandardError));
                ClipStore.TryDeleteFile(tmp);
            }

            var attempts = new List<(string Encoder, bool HwDecode)>();
            if (_media.UseNvenc)
            {
                attempts.Add(("h264_nvenc", true));
                attempts.Add(("h264_nvenc", false));
            }
            attempts.Add(("libx264", false));

            string lastError = "ffmpeg failed";
            int maxHeight = Math.Max(2, _options.ProxyMaxHeight - (_options.ProxyMaxHeight % 2));
            foreach (var (encoder, hwDecode) in attempts)
            {
                ct.ThrowIfCancellationRequested();
                ClipStore.TryDeleteFile(tmp);
                string filter = $"scale=-2:'if(gte(ih,{maxHeight}),{maxHeight},-2)'";
                var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin" };
                if (hwDecode) args.AddRange(["-hwaccel", "cuda"]);
                args.AddRange(["-i", input, "-map", $"0:v:{vt}"]);
                if (hasAudio) args.AddRange(["-map", $"0:a:{at}"]);
                args.AddRange(["-vf", filter]);
                if (encoder == "h264_nvenc")
                {
                    args.AddRange(["-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", "26", "-b:v", "0",
                        "-maxrate", "12M", "-bufsize", "24M", "-pix_fmt", "yuv420p"]);
                }
                else
                {
                    args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p"]);
                }
                if (hasAudio) args.AddRange(["-c:a", "aac", "-b:a", "160k", "-ac", "2"]);
                args.AddRange(["-movflags", "+faststart", "-progress", "pipe:1", "-nostats", "-f", "mp4", tmp]);

                DateTime lastProgress = DateTime.MinValue;
                double duration = clip.Duration;
                var result = await FfmpegRunner.RunAsync(_media.FfmpegPath, args, TimeSpan.FromMinutes(90), ct, onStdoutLine: line =>
                {
                    if (duration <= 0) return;
                    double? seconds = ParseOutTime(line);
                    if (seconds == null) return;
                    var now = DateTime.UtcNow;
                    if ((now - lastProgress).TotalMilliseconds < 750) return;
                    lastProgress = now;
                    _clips.SetProxyProgress(clipId, vt, at, Math.Clamp(seconds.Value / duration * 100.0, 0, 99));
                }).ConfigureAwait(false);

                if (result.Success && File.Exists(tmp) && new FileInfo(tmp).Length > 0)
                {
                    string label = encoder == "h264_nvenc" ? (hwDecode ? "nvenc" : "nvenc-cpu-decode") : "libx264";
                    Finish(clipId, vt, at, version, tmp, outPath, label);
                    _log.LogInformation("Proxy ready for {ClipId} v{Version} vt={Vt} at={At} via {Encoder}", clipId, version, vt, at, label);
                    return true;
                }
                lastError = Tail(result.StandardError) + (result.TimedOut ? " (timeout)" : string.Empty);
                _log.LogWarning("Proxy attempt {Encoder} (hwdecode={Hw}) failed for {ClipId}: {Error}", encoder, hwDecode, clipId, lastError);
            }

            ClipStore.TryDeleteFile(tmp);
            _clips.FailProxy(clipId, vt, at, lastError);
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            ClipStore.TryDeleteFile(tmp);
            // Leave the row queued/running state consistent for the next server start; the worker requeues running jobs.
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Proxy job exception for {ClipId}", clipId);
            ClipStore.TryDeleteFile(tmp);
            _clips.FailProxy(clipId, vt, at, ex.Message);
            return false;
        }
    }

    private void Finish(string clipId, int vt, int at, int version, string tmp, string outPath, string encoder)
    {
        File.Move(tmp, outPath, overwrite: true);
        string fileName = Path.GetFileName(outPath);
        // Remove proxy files of older clip versions for this track pair.
        string prefix = $"{clipId}_v{vt}_a{at}_";
        try
        {
            foreach (var old in Directory.EnumerateFiles(_store.ProxiesDir, prefix + "*.mp4"))
            {
                if (!string.Equals(Path.GetFileName(old), fileName, StringComparison.OrdinalIgnoreCase)) ClipStore.TryDeleteFile(old);
            }
        }
        catch { /* best effort */ }
        long size = new FileInfo(outPath).Length;
        _clips.CompleteProxy(clipId, vt, at, fileName, "h264", encoder, size, CloudTime.NowIso());
    }

    private static double? ParseOutTime(string line)
    {
        int eq = line.IndexOf('=');
        if (eq <= 0) return null;
        string key = line[..eq].Trim();
        if (key != "out_time_us" && key != "out_time_ms") return null;
        string val = line[(eq + 1)..].Trim();
        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long micros) && micros >= 0)
            return micros / 1_000_000.0;
        return null;
    }

    private static string Tail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "ffmpeg failed";
        string t = text.Trim();
        return t.Length > 400 ? t[^400..] : t;
    }
}
