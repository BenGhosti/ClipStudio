using System.Diagnostics;
using ClipStudio.Core;
using NAudio.Wave;

namespace ClipStudio.App;

/// <summary>
/// Leichtgewichtiger FFmpeg-basierter Player für Bibliotheks-Vorschauen (stumm, klein, Loop) und den
/// In-App-Viewer (Video + live gemischter Audio-Mix aus den Einzelspuren).
/// Video: rohe BGRA-Frames über stdout, getaktet auf die Ziel-FPS. Audio: PCM über stdout → NAudio.
/// Alle Methoden (außer CopyFrameTo) werden vom UI-Thread aufgerufen.
/// </summary>
internal sealed class FfmpegMediaPlayer : IDisposable
{
    private readonly string _ffmpegPath;
    private readonly string _filePath;
    private readonly string? _httpHeaders;
    private readonly int _videoStream;
    private readonly int _fps;
    private readonly bool _loop;
    private readonly bool _audioEnabled;
    private readonly double _duration;

    public int Width { get; }
    public int Height { get; }
    public bool HasVideo => _videoStream >= 0 && Width > 0 && Height > 0;
    public bool IsPlaying { get; private set; }
    public double Duration => _duration;
    public string FilePath => _filePath;

    private const int BytesPerAudioBlock = 3840 * 2; // 40 ms s16le stereo 48 kHz

    private readonly object _frameLock = new();
    private byte[] _front = [];
    private long _frameSeq;

    private Thread? _videoThread;
    private Thread? _audioThread;
    private Process? _videoProc;
    private Process? _audioProc;
    private CancellationTokenSource? _audioCts;
    private CancellationTokenSource? _playCts;
    private readonly Stopwatch _clock = new();
    private double _basePos;
    private List<AudioMixStem> _stems = [];

    public int VolumePercent
    {
        get => _volumePercent;
        set
        {
            _volumePercent = Math.Clamp(value, 0, 150);
            lock (_audioLock)
            {
                if (_waveOut != null)
                {
                    try { _waveOut.Volume = Math.Clamp(_volumePercent / 100f, 0f, 1f); } catch { /* ignore */ }
                }
            }
        }
    }
    private int _volumePercent = 100;
    private readonly object _audioLock = new();
    private WaveOut? _waveOut;

    /// <summary>
    /// Synchronizes the independent video and audio FFmpeg processes: both signal when they are ready with their
    /// first frame / first pre-buffered audio block and wait for each other before starting, so audio and video
    /// begin at the same instant (also on every loop iteration). The shared playback clock starts at that moment.
    /// </summary>
    private sealed class LoopSync
    {
        private readonly object _lock = new();
        private int _videoCycle = -1, _audioCycle = -1;
        private int _clockStarted;
        private readonly bool _hasVideo, _hasAudio;

        public LoopSync(bool hasVideo, bool hasAudio)
        {
            _hasVideo = hasVideo;
            _hasAudio = hasAudio;
        }

        public void Ready(bool video, int cycle)
        {
            lock (_lock)
            {
                if (video) _videoCycle = Math.Max(_videoCycle, cycle);
                else _audioCycle = Math.Max(_audioCycle, cycle);
                Monitor.PulseAll(_lock);
            }
        }

        public bool WaitOther(bool video, int cycle, CancellationToken ct, int timeoutMs)
        {
            if (!_hasVideo || !_hasAudio) return !ct.IsCancellationRequested;
            var sw = Stopwatch.StartNew();
            lock (_lock)
            {
                while ((video ? _audioCycle : _videoCycle) < cycle)
                {
                    if (ct.IsCancellationRequested) return false;
                    if (sw.ElapsedMilliseconds > timeoutMs) break;
                    Monitor.Wait(_lock, 3);
                }
            }
            return !ct.IsCancellationRequested;
        }

        public bool ClaimClockStart() => Interlocked.Exchange(ref _clockStarted, 1) == 0;
    }

    public FfmpegMediaPlayer(string ffmpegPath, string filePath, int videoStream, int width, int height, int fps,
        bool loop, bool audioEnabled, double durationSeconds, IEnumerable<AudioMixStem>? stems = null, string? httpHeaders = null)
    {
        _ffmpegPath = ffmpegPath;
        _filePath = filePath;
        _httpHeaders = httpHeaders;
        _videoStream = videoStream;
        Width = width;
        Height = height;
        _fps = Math.Clamp(fps, 5, 60);
        _loop = loop;
        _audioEnabled = audioEnabled;
        _duration = Math.Max(0, durationSeconds);
        _stems = stems?.ToList() ?? [];
    }

    public double PositionSeconds
    {
        get
        {
            double pos = IsPlaying ? _basePos + _clock.Elapsed.TotalSeconds : _basePos;
            if (_duration > 0.01) pos = Math.Min(pos, _duration);
            return Math.Max(0, pos);
        }
    }

    /// <summary>Startet die Wiedergabe ab <paramref name="fromSeconds"/> (beendet eine laufende Wiedergabe vorher).</summary>
    public void Play(double fromSeconds = 0)
    {
        StopInternal(keepState: true);
        double start = Math.Max(0, fromSeconds);
        if (_duration > 0.05 && start >= _duration - 0.06) start = 0;
        _basePos = start;
        _playCts?.Dispose();
        _playCts = new CancellationTokenSource();
        var ct = _playCts.Token;
        IsPlaying = true;
        _clock.Reset();
        lock (_frameLock) { _frameSeq++; }
        bool audioActive = _audioEnabled && _stems.Any(s => s.Enabled && s.Gain > 0.0001 && s.StreamIndex >= 0);
        var sync = new LoopSync(HasVideo, audioActive);
        // Both pipelines start in parallel but wait for each other at the first frame / first pre-buffered audio block,
        // so playback (and every seek/loop) starts with audio and video in sync.
        if (audioActive) StartAudio(start, sync);
        if (HasVideo)
        {
            // Eigener Token pro Wiedergabe: ein alter Thread kann nie eine neue Wiedergabe stoppen.
            _videoThread = new Thread(() => VideoLoop(start, ct, sync)) { IsBackground = true, Name = "ClipStudio preview video" };
            _videoThread.Start();
        }
    }

    public void Pause()
    {
        if (!IsPlaying) return;
        double pos = PositionSeconds;
        StopInternal(keepState: true);
        _basePos = pos;
    }

    public void Stop()
    {
        StopInternal(keepState: false);
        _basePos = 0;
    }

    public void Seek(double seconds)
    {
        double pos = Math.Clamp(seconds, 0, _duration > 0.01 ? _duration : seconds);
        if (IsPlaying) Play(pos);
        else _basePos = pos;
    }

    /// <summary>
    /// Ändert den Audio-Mix (Spuren/pegel). Läuft die Wiedergabe, wird die Wiedergabe an der aktuellen Position neu
    /// gestartet (Audio + Video synchron über die Start-Synchronisation) – ein allein neu gestarteter Audio-Stream
    /// würde durch FFmpeg-Start und Vorpuffern einige hundert Millisekunden versetzt laufen.
    /// </summary>
    public void SetStems(IEnumerable<AudioMixStem> stems)
    {
        _stems = stems.ToList();
        if (!IsPlaying || !_audioEnabled) return;
        double pos = PositionSeconds;
        if (_duration > 0.05 && pos >= _duration - 0.08) return;
        Play(pos);
    }

    private void StopInternal(bool keepState)
    {
        IsPlaying = false;
        try { _playCts?.Cancel(); } catch { /* ignore */ }
        _clock.Stop();
        // Kill the FFmpeg pipelines right away and let the old worker threads finish in the background. Joining them
        // here blocked the UI thread on every pause/seek/resume, which made play/pause feel sluggish and unreliable.
        StopAudio();
        var vt = _videoThread;
        _videoThread = null;
        KillProcess(ref _videoProc);
        if (!keepState) _basePos = 0;
    }

    private static void KillProcess(ref Process? proc)
    {
        var p = proc;
        proc = null;
        if (p == null) return;
        // Plain Kill() avoids the tree walk overhead of Kill(entireProcessTree: true) on every pause/seek click.
        try { if (!p.HasExited) p.Kill(); } catch { /* ignore */ }
        try { p.Dispose(); } catch { /* ignore */ }
    }

    // ------------------------------------------------------------------ Video

    private static bool ReadExact(Stream s, byte[] buf, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buf, read, count - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private void VideoLoop(double startPos, CancellationToken ct, LoopSync sync)
    {
        int frameBytes = Width * Height * 4;
        var front = new byte[frameBytes];
        var back = new byte[frameBytes];
        double pos = startPos;
        double frameDur = 1.0 / _fps;
        int cycle = 0;
        bool signaled = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_duration > 0.05 && pos >= _duration - 0.08)
                {
                    if (!_loop) break;
                    pos = 0;
                }
                Process? proc = null;
                long frames = 0;
                bool cycleReady = false;
                try
                {
                    var psi = new ProcessStartInfo(_ffmpegPath)
                    {
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                        RedirectStandardInput = true, CreateNoWindow = true
                    };
                    foreach (var a in MediaCommands.PreviewVideoArgs(_filePath, _videoStream, Width, Height, pos, _fps, _httpHeaders)) psi.ArgumentList.Add(a);
                    proc = Process.Start(psi);
                    if (proc == null) break;
                    _videoProc = proc;
                    try { proc.StandardInput.Close(); } catch { /* ignore */ }
                    _ = proc.StandardError.ReadToEndAsync();
                    var stream = proc.StandardOutput.BaseStream;
                    var clock = new Stopwatch();
                    while (!ct.IsCancellationRequested)
                    {
                        if (!ReadExact(stream, back, frameBytes)) break;
                        if (!cycleReady)
                        {
                            // First decoded frame is ready: wait for the audio pipeline (pre-buffered) and start together.
                            cycleReady = true;
                            signaled = true;
                            sync.Ready(video: true, cycle);
                            sync.WaitOther(video: true, cycle, ct, 1500);
                            if (ct.IsCancellationRequested) break;
                            if (sync.ClaimClockStart()) _clock.Restart();
                            clock.Restart();
                        }
                        lock (_frameLock)
                        {
                            var tmp = front;
                            front = back;
                            back = tmp;
                            _front = front;
                            _frameSeq++;
                        }
                        frames++;
                        double wait = frames * frameDur - clock.Elapsed.TotalSeconds;
                        if (wait > 0.003) Thread.Sleep((int)Math.Min(200, wait * 1000));
                    }
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested) Log.Warn("Video preview failed: " + ex.Message);
                }
                finally
                {
                    try { if (proc != null && !proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    try { proc?.Dispose(); } catch { /* ignore */ }
                    if (ReferenceEquals(_videoProc, proc)) _videoProc = null;
                }
                if (ct.IsCancellationRequested) break;
                pos += frames * frameDur;
                if (!_loop) break;
                pos = 0;
                cycle++;
            }
        }
        finally
        {
            if (!signaled)
            {
                // Never leave the audio pipeline waiting if the video pipeline failed to start.
                sync.Ready(video: true, cycle);
                if (sync.ClaimClockStart()) { try { _clock.Restart(); } catch { /* ignore */ } }
            }
            if (!ct.IsCancellationRequested && !_loop && _playCts?.Token == ct)
            {
                // Ende des Clips erreicht: Wiedergabe beenden (Position bleibt am Ende stehen).
                double end = _duration > 0.05 ? _duration : _basePos + _clock.Elapsed.TotalSeconds;
                try { _audioCts?.Cancel(); KillProcess(ref _audioProc); } catch { /* ignore */ }
                _basePos = Math.Max(0, end);
                IsPlaying = false;
                _clock.Stop();
            }
        }
    }

    /// <summary>Kopiert den zuletzt dekodierten Frame (BGRA, Width×Height) nach <paramref name="destination"/>. True = neuer Frame vorhanden.</summary>
    public bool CopyFrameTo(byte[] destination, ref long lastSeq)
    {
        lock (_frameLock)
        {
            if (_front.Length == 0 || _frameSeq == lastSeq || destination.Length < _front.Length) return false;
            Buffer.BlockCopy(_front, 0, destination, 0, _front.Length);
            lastSeq = _frameSeq;
            return true;
        }
    }

    // ------------------------------------------------------------------ Audio

    private void StartAudio(double startPos, LoopSync sync)
    {
        if (!_audioEnabled || _ffmpegPath.Length == 0) return;
        var active = _stems.Where(s => s.Enabled && s.Gain > 0.0001 && s.StreamIndex >= 0).ToList();
        if (active.Count == 0) { sync.Ready(video: false, 0); return; }
        var cts = new CancellationTokenSource();
        _audioCts = cts;
        _audioThread = new Thread(() => AudioLoop(active, startPos, cts.Token, sync)) { IsBackground = true, Name = "ClipStudio preview audio" };
        _audioThread.Start();
    }

    private void StopAudio()
    {
        var cts = _audioCts;
        _audioCts = null;
        try { cts?.Cancel(); } catch { /* ignore */ }
        KillProcess(ref _audioProc);
        _audioThread = null;
        // No Join here: the audio thread notices the cancelled token / closed pipe and disposes its WaveOut itself.
        cts?.Dispose();
    }

    private void AudioLoop(List<AudioMixStem> active, double startPos, CancellationToken token, LoopSync sync)
    {
        Process? proc = null;
        WaveOut? output = null;
        BufferedWaveProvider? buffer = null;
        bool signaled = false;
        int cycle = 0;
        try
        {
            buffer = new BufferedWaveProvider(new WaveFormat(AudioConst.SampleRate, 16, 2))
            {
                DiscardOnBufferOverflow = true,
                ReadFully = false
            };
            var chunk = new byte[BytesPerAudioBlock * 2];
            // Short pre-buffer so WaveOut never underruns right at the start, without adding noticeable latency.
            const int prebufferTarget = 48000 * 4 / 10; // 0.1 s s16le stereo 48 kHz
            const int highWater = 48000 * 4;           // 0.25 s - pause reading above this until playback catches up
            double nextStart = Math.Max(0, startPos);
            while (!token.IsCancellationRequested)
            {
                List<string> args;
                try { args = MediaCommands.AudioMixArgs(_filePath, active, nextStart, _httpHeaders); }
                catch { break; }
                var psi = new ProcessStartInfo(_ffmpegPath)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    RedirectStandardInput = true, CreateNoWindow = true
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                proc = Process.Start(psi);
                if (proc == null) break;
                _audioProc = proc;
                try { proc.StandardInput.Close(); } catch { /* ignore */ }
                _ = proc.StandardError.ReadToEndAsync();
                var stream = proc.StandardOutput.BaseStream;

                while (buffer.BufferedBytes < prebufferTarget && !token.IsCancellationRequested)
                {
                    int pn = stream.Read(chunk, 0, chunk.Length);
                    if (pn <= 0) break;
                    buffer.AddSamples(chunk, 0, pn);
                }
                if (token.IsCancellationRequested) break;
                if (buffer.BufferedBytes == 0)
                {
                    // No audio data - release the video pipeline so it does not wait.
                    sync.Ready(video: false, cycle);
                    signaled = true;
                    break;
                }

                if (output == null)
                {
                    output = new WaveOut();
                    output.Init(buffer);
                    try { output.Volume = Math.Clamp(_volumePercent / 100f, 0f, 1f); } catch { /* some devices do not support volume */ }
                    lock (_audioLock) { _waveOut = output; }
                }

                // Pre-buffered and ready: wait for the video pipeline (same cycle) and start playback together.
                sync.Ready(video: false, cycle);
                if (cycle == 0) signaled = true;
                sync.WaitOther(video: false, cycle, token, 1500);
                if (token.IsCancellationRequested) break;
                if (sync.ClaimClockStart()) { try { _clock.Restart(); } catch { /* ignore */ } }
                if (output.PlaybackState != PlaybackState.Playing && buffer.BufferedBytes > 0)
                {
                    try { output.Play(); } catch { /* ignore */ }
                }

                bool ended = false;
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        while (buffer.BufferedBytes > highWater && !token.IsCancellationRequested) Thread.Sleep(10);
                    }
                    catch { /* ignore */ }
                    if (token.IsCancellationRequested) break;
                    // Safety net: restart WaveOut if NAudio ever stopped on a short underrun.
                    if (output.PlaybackState == PlaybackState.Stopped && buffer.BufferedBytes > 0)
                    {
                        try { output.Play(); } catch { /* ignore */ }
                    }
                    int n = stream.Read(chunk, 0, chunk.Length);
                    if (n <= 0) { ended = true; break; }
                    buffer.AddSamples(chunk, 0, n);
                }

                try { if (proc != null && !proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                try { proc?.Dispose(); } catch { /* ignore */ }
                if (ReferenceEquals(_audioProc, proc)) _audioProc = null;
                proc = null;

                if (token.IsCancellationRequested || !ended || !_loop) break;
                nextStart = 0; // Hover preview: audio loops like the video
                cycle++;
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) Log.Warn("Audio preview failed: " + ex.Message);
        }
        finally
        {
            if (!signaled)
            {
                try
                {
                    sync.Ready(video: false, 0);
                    if (sync.ClaimClockStart()) _clock.Restart();
                }
                catch { /* ignore */ }
            }
            lock (_audioLock) { if (ReferenceEquals(_waveOut, output)) _waveOut = null; }
            try { output?.Stop(); } catch { /* ignore */ }
            try { output?.Dispose(); } catch { /* ignore */ }
            try { if (proc != null && !proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            try { proc?.Dispose(); } catch { /* ignore */ }
            if (ReferenceEquals(_audioProc, proc)) _audioProc = null;
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
