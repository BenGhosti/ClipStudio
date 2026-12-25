using ClipStudio.Core;

namespace ClipStudio.Cloud.Media;

/// <summary>FFmpeg/ffprobe paths and hardware-encoder detection (NVENC with CPU fallback).</summary>
public sealed class MediaTools
{
    public string FfmpegPath { get; }
    public string FfprobePath { get; }
    public bool UseNvenc { get; private set; }
    public string TranscodeMode { get; }

    private readonly ILogger<MediaTools> _log;

    public MediaTools(CloudOptions options, ILogger<MediaTools> log)
    {
        _log = log;
        TranscodeMode = (options.Transcode ?? "auto").Trim().ToLowerInvariant();
        FfmpegPath = ResolveBinary(options.Ffmpeg, "ffmpeg");
        FfprobePath = ResolveBinary(options.Ffprobe, "ffprobe");
    }

    private static string ResolveBinary(string configured, string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        // Fallback: look on PATH so local development/tests work without absolute paths.
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* ignore malformed PATH entries */ }
        }
        return configured;
    }

    public bool FfmpegAvailable => File.Exists(FfmpegPath);
    public bool FfprobeAvailable => File.Exists(FfprobePath);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _log.LogInformation("FFmpeg: {Ffmpeg}, ffprobe: {Ffprobe}, transcode mode: {Mode}", FfmpegPath, FfprobePath, TranscodeMode);
        UseNvenc = false;
        if (TranscodeMode == "cpu")
        {
            _log.LogInformation("Hardware encoding disabled by configuration (CPU only).");
            return;
        }
        if (!FfmpegAvailable)
        {
            _log.LogWarning("FFmpeg binary not found at {Path} - thumbnail/proxy/retag jobs will fail.", FfmpegPath);
            return;
        }
        bool ok = await TestNvencAsync(ct).ConfigureAwait(false);
        if (TranscodeMode == "nvenc")
        {
            UseNvenc = true;
            if (!ok) _log.LogWarning("CLIPSTUDIO__TRANSCODE=nvenc is forced, but the test encode failed; proxy jobs will try NVENC and fall back to CPU if needed.");
            else _log.LogInformation("NVENC available.");
            return;
        }
        UseNvenc = ok;
        _log.LogInformation(ok ? "NVENC available." : "NVENC not available - browser proxies use CPU encoding (libx264).");
    }

    private async Task<bool> TestNvencAsync(CancellationToken ct)
    {
        try
        {
            var args = new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin",
                "-f", "lavfi", "-i", "color=c=black:s=256x144:d=0.2:r=30",
                "-c:v", "h264_nvenc", "-f", "null", "-"
            };
            var result = await FfmpegRunner.RunAsync(FfmpegPath, args, TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
            return result.Success;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "NVENC detection failed.");
            return false;
        }
    }
}
