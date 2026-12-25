using System.Diagnostics;
using System.Text;

namespace ClipStudio.Core;

/// <summary>
/// Ein Videostream (ein Monitor): startet FFmpeg (ddagrab -> Encoder -> MPEG-TS auf stdout),
/// füttert den TsGopRing und liefert beim Speichern einen VideoClipSnapshot.
/// </summary>
public sealed class VideoCaptureTrack : IDisposable
{
    private readonly MonitorInfo _monitor;
    private readonly VideoSettings _settings;
    private readonly EncoderChoice _encoder;
    private readonly int _width;
    private readonly int _height;
    private readonly double _bitrateMbps;
    private readonly string _sessionWorkDir;
    private readonly bool _continuous;
    private readonly Action<string, Exception?>? _onError;

    private Process? _process;
    private string _ffmpegPath = string.Empty;
    private Task? _readTask;
    private Task? _errTask;
    private readonly List<string> _errTail = [];
    private readonly object _errLock = new();
    private volatile bool _stopping;
    private int _exited;

    internal TsGopRing Ring { get; }
    public MonitorInfo Monitor => _monitor;
    public EncoderChoice Encoder => _encoder;
    public int OutputWidth => _width;
    public int OutputHeight => _height;
    public int Fps => _settings.Fps;
    public double BitrateMbps => _bitrateMbps;
    public string CodecTag => _encoder.Codec switch
    {
        VideoCodecKind.H264 => "h264",
        VideoCodecKind.Hevc => "hevc",
        VideoCodecKind.Av1 => "av1",
        _ => "h264"
    };
    public string? TempTsPath { get; }

    public VideoCaptureTrack(long engineT0Qpc, MonitorInfo monitor, VideoSettings settings, EncoderChoice encoder,
        int width, int height, double bitrateMbps, string sessionWorkDir, bool continuous, Action<string, Exception?>? onError = null)
    {
        _monitor = monitor;
        _settings = settings.Clone();
        _encoder = encoder;
        _width = width;
        _height = height;
        _bitrateMbps = bitrateMbps;
        _sessionWorkDir = sessionWorkDir;
        _continuous = continuous;
        _onError = onError;

        if (continuous)
        {
            TempTsPath = Path.Combine(sessionWorkDir, $"video_mon{monitor.Index}.ts");
        }
        long ramBudgetBytes = Math.Max(64, settings.VideoRamBudgetMb) * 1024L * 1024L / Math.Max(1, settings.MonitorIndices.Count);
        long clipFrames = Math.Max(1, settings.ClipLengthSeconds) * (long)AudioConst.SampleRate;
        Ring = new TsGopRing(engineT0Qpc, clipFrames, ramBudgetBytes, continuous, TempTsPath);
    }

    public string BuildArgumentString()
    {
        return string.Join(" ", BuildArguments().Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
    }

    public List<string> BuildArguments()
    {
        int fps = Math.Clamp(_settings.Fps, 15, 120);
        int gop = Math.Max(1, _settings.GopSeconds) * fps;
        int kbps = Math.Max(300, (int)Math.Round(_bitrateMbps * 1000.0));
        int maxKbps = (int)Math.Round(kbps * 1.3);
        int bufKbps = kbps * 2;

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostats", "-nostdin",
            "-f", "lavfi", "-i", $"ddagrab=output_idx={_monitor.Index}:framerate={fps}:draw_mouse=1"
        };

        string vf = "hwdownload,format=bgra";
        if (_width != _monitor.Width || _height != _monitor.Height)
        {
            vf += $",scale={_width}:{_height}:flags=fast_bilinear";
        }
        vf += ",format=yuv420p";
        args.AddRange(["-vf", vf, "-fps_mode", "cfr"]);

        string enc = _encoder.Name;
        string qualityName = _settings.Preset switch
        {
            QualityPreset.SpaceSaving => "speed",
            QualityPreset.High => "quality",
            _ => "balanced"
        };

        switch (enc)
        {
            case "libx264":
                args.AddRange(["-c:v", enc, "-preset", "veryfast", "-bf", "0", "-g", gop.ToString(), "-keyint_min", gop.ToString(),
                    "-sc_threshold", "0", "-b:v", $"{kbps}k", "-maxrate", $"{maxKbps}k", "-bufsize", $"{bufKbps}k", "-pix_fmt", "yuv420p"]);
                break;
            case "libx265":
                args.AddRange(["-c:v", enc, "-preset", "veryfast", "-tune", "zerolatency", "-bf", "0", "-g", gop.ToString(),
                    "-keyint_min", gop.ToString(), "-x265-params", "scenecut=0:open-gop=0", "-b:v", $"{kbps}k",
                    "-maxrate", $"{maxKbps}k", "-bufsize", $"{bufKbps}k", "-pix_fmt", "yuv420p"]);
                break;
            case "libsvtav1":
                args.AddRange(["-c:v", enc, "-preset", "10", "-g", gop.ToString(), "-b:v", $"{kbps}k", "-pix_fmt", "yuv420p"]);
                break;
            default:
                if (enc.EndsWith("_amf", StringComparison.OrdinalIgnoreCase))
                {
                    args.AddRange(["-c:v", enc]);
                    if (!enc.StartsWith("av1_", StringComparison.OrdinalIgnoreCase))
                    {
                        args.AddRange(["-quality", qualityName]);
                    }
                    args.AddRange(["-rc", "cbr", "-b:v", $"{kbps}k", "-minrate", $"{kbps}k", "-maxrate", $"{kbps}k",
                        "-bufsize", $"{bufKbps}k", "-bf", "0", "-g", gop.ToString()]);
                    if (!enc.StartsWith("av1_", StringComparison.OrdinalIgnoreCase)) args.AddRange(["-aud", "1"]);
                }
                else if (enc.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase))
                {
                    args.AddRange(["-c:v", enc, "-preset", "p4", "-rc", "cbr", "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k",
                        "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-bf", "0"]);
                }
                else if (enc.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase))
                {
                    args.AddRange(["-c:v", enc, "-preset", "veryfast", "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k",
                        "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-bf", "0"]);
                }
                else
                {
                    args.AddRange(["-c:v", enc, "-b:v", $"{kbps}k", "-maxrate", $"{maxKbps}k", "-bufsize", $"{bufKbps}k", "-g", gop.ToString(), "-bf", "0"]);
                }
                break;
        }

        args.AddRange(["-f", "mpegts", "-muxdelay", "0", "-muxpreload", "0", "-flush_packets", "1", "pipe:1"]);
        return args;
    }

    public void Start(string ffmpegPath)
    {
        _ffmpegPath = ffmpegPath;
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };
        foreach (var a in BuildArguments()) psi.ArgumentList.Add(a);

        _process = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg konnte nicht gestartet werden.");
        try { _process.StandardInput.Close(); } catch { /* egal */ }
        _errTail.Clear();
        _readTask = Task.Run(ReadStdoutLoopAsync);
        _errTask = Task.Run(ReadStderrLoopAsync);
        _ = Task.Run(WatchExitAsync);
    }

    private async Task ReadStdoutLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        try
        {
            var stream = _process?.StandardOutput.BaseStream;
            if (stream == null) return;
            while (true)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (n <= 0) break;
                Ring.Feed(buffer.AsSpan(0, n), Stopwatch.GetTimestamp());
            }
        }
        catch (Exception ex)
        {
            if (!_stopping) Log.Warn("Video-Stdout-Lesefehler: " + ex.Message);
        }
    }

    private async Task ReadStderrLoopAsync()
    {
        try
        {
            var reader = _process?.StandardError;
            if (reader == null) return;
            while (true)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (_errLock)
                {
                    _errTail.Add(line);
                    if (_errTail.Count > 20) _errTail.RemoveAt(0);
                }
            }
        }
        catch { /* egal */ }
    }

    private async Task WatchExitAsync()
    {
        var proc = _process;
        if (proc == null) return;
        try { await proc.WaitForExitAsync().ConfigureAwait(false); } catch { return; }
        if (_stopping || Interlocked.Exchange(ref _exited, 1) != 0) return;
        await Task.Delay(80).ConfigureAwait(false);
        string msg = GetErrorTail();
        Log.Error($"Video-Capture-Prozess unerwartet beendet (Monitor {_monitor.Label}, Exit {proc.ExitCode}): {msg}");
        // Startfehler werden von WaitUntilReadyAsync gemeldet (inkl. Wiederholungsversuch), nicht zusätzlich als Laufzeitfehler.
        if (!Ring.IsReady) return;
        _onError?.Invoke($"{_monitor.Label}: Videoaufnahme unterbrochen ({msg})", null);
    }

    public string GetErrorTail()
    {
        lock (_errLock)
        {
            return _errTail.Count == 0 ? "keine Fehlermeldung" : string.Join(" | ", _errTail.TakeLast(4));
        }
    }

    public async Task WaitUntilReadyAsync(int timeoutMs = 12000, int attempts = 3)
    {
        for (int attempt = 1; ; attempt++)
        {
            var sw = Stopwatch.StartNew();
            bool retry = false;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (Ring.IsReady) return;
                if (_process == null || _process.HasExited)
                {
                    await Task.Delay(60).ConfigureAwait(false);
                    string tail = GetErrorTail();
                    if (attempt < attempts && !string.IsNullOrEmpty(_ffmpegPath))
                    {
                        // ddagrab/DXGI-Desktop-Duplikation liefert gelegentlich direkt nach einem anderen Capture
                        // "Operation not permitted" – kurzer Abstand und neuer Versuch behebt das.
                        Log.Warn($"Videoaufnahme ({_monitor.Label}) Startversuch {attempt} fehlgeschlagen – neuer Versuch: {tail}");
                        await Task.Delay(300 * attempt).ConfigureAwait(false);
                        Interlocked.Exchange(ref _exited, 0);
                        _stopping = false;
                        try { _process?.Dispose(); } catch { /* egal */ }
                        Start(_ffmpegPath);
                        retry = true;
                        break;
                    }
                    throw new InvalidOperationException($"Videoaufnahme ({_monitor.Label}) konnte nicht gestartet werden: {tail}");
                }
                await Task.Delay(40).ConfigureAwait(false);
            }
            if (retry) continue;
            throw new TimeoutException($"Videoaufnahme ({_monitor.Label}) lieferte nicht rechtzeitig Bilder: {GetErrorTail()}");
        }
    }

    public VideoClipSnapshot? CreateSnapshot(long pressFrame)
    {
        return Ring.CreateSnapshot(pressFrame, _monitor.Index, _monitor.Label, _width, _height, Fps, CodecTag, _encoder.Name, _bitrateMbps);
    }

    /// <summary>Stoppt FFmpeg und wartet, bis die restlichen TS-Pakete verarbeitet sind.</summary>
    public async Task StopAsync()
    {
        if (_stopping) return;
        _stopping = true;
        var proc = _process;
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await proc.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch { /* egal */ }
        }
        try { if (_readTask != null) await _readTask.ConfigureAwait(false); } catch { /* egal */ }
        try { if (_errTask != null) await _errTask.ConfigureAwait(false); } catch { /* egal */ }
    }

    public void Stop() => StopAsync().GetAwaiter().GetResult();

    public (int Gops, long Bytes, long BufferedFrames) GetStats() => Ring.GetStats();

    public void Dispose()
    {
        _stopping = true;
        try
        {
            if (_process != null && !_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch { /* egal */ }
        try { _process?.Dispose(); } catch { /* egal */ }
        _process = null;
    }
}
