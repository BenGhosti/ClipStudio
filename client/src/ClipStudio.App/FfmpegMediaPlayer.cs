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
        _clock.Restart();
        lock (_frameLock) { _frameSeq++; }
        // Audio zuerst starten: FFmpeg-Start + Vorpuffern laufen parallel zum Video-Decoder an.
        if (_audioEnabled) StartAudio(start);
        if (HasVideo)
        {
            // Eigener Token pro Wiedergabe: ein alter Thread kann nie eine neue Wiedergabe stoppen.
            _videoThread = new Thread(() => VideoLoop(start, ct)) { IsBackground = true, Name = "ClipStudio preview video" };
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

    /// <summary>Ändert den Audio-Mix (Spuren/pegel) – läuft die Wiedergabe, wird nur der Audio-Stream neu gestartet.</summary>
    public void SetStems(IEnumerable<AudioMixStem> stems)
    {
        _stems = stems.ToList();
        if (!IsPlaying || !_audioEnabled) return;
        StopAudio();
        double pos = PositionSeconds;
        if (_duration <= 0.05 || pos < _duration - 0.08) StartAudio(pos);
    }

    private void StopInternal(bool keepState)
    {
        IsPlaying = false;
        try { _playCts?.Cancel(); } catch { /* ignore */ }
        _clock.Stop();
        StopAudio();
        var vt = _videoThread;
        _videoThread = null;
        KillProcess(ref _videoProc);
        if (vt != null && vt != Thread.CurrentThread)
        {
            try { vt.Join(1200); } catch { /* ignore */ }
        }
        if (!keepState) _basePos = 0;
    }

    private static void KillProcess(ref Process? proc)
    {
        var p = proc;
        proc = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* ignore */ }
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

    private void VideoLoop(double startPos, CancellationToken ct)
    {
        int frameBytes = Width * Height * 4;
        var front = new byte[frameBytes];
        var back = new byte[frameBytes];
        double pos = startPos;
        double frameDur = 1.0 / _fps;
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
                    var clock = Stopwatch.StartNew();
                    while (!ct.IsCancellationRequested)
                    {
                        if (!ReadExact(stream, back, frameBytes)) break;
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
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested && !_loop && ReferenceEquals(_playCts?.Token, ct))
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

    private void StartAudio(double startPos)
    {
        if (!_audioEnabled || _ffmpegPath.Length == 0) return;
        var active = _stems.Where(s => s.Enabled && s.Gain > 0.0001 && s.StreamIndex >= 0).ToList();
        if (active.Count == 0) return;
        var cts = new CancellationTokenSource();
        _audioCts = cts;
        _audioThread = new Thread(() => AudioLoop(active, startPos, cts.Token)) { IsBackground = true, Name = "ClipStudio preview audio" };
        _audioThread.Start();
    }

    private void StopAudio()
    {
        var cts = _audioCts;
        _audioCts = null;
        try { cts?.Cancel(); } catch { /* ignore */ }
        KillProcess(ref _audioProc);
        var t = _audioThread;
        _audioThread = null;
        if (t != null && t != Thread.CurrentThread)
        {
            try { t.Join(1500); } catch { /* ignore */ }
        }
        cts?.Dispose();
    }

    private void AudioLoop(List<AudioMixStem> active, double startPos, CancellationToken token)
    {
        Process? proc = null;
        WaveOut? output = null;
        BufferedWaveProvider? buffer = null;
        try
        {
            buffer = new BufferedWaveProvider(new WaveFormat(AudioConst.SampleRate, 16, 2))
            {
                DiscardOnBufferOverflow = true,
                ReadFully = false
            };
            var chunk = new byte[BytesPerAudioBlock * 2];
            // Kurz vorpuffern: NAudio beendet die Wiedergabe, wenn der Puffer beim Start leer ist, zu viel Vorpuffer
            // verzögert aber den ersten Ton beim Hover. 0,2 s reichen; danach läuft der Puffer nie leer.
            const int prebufferTarget = 48000 * 4 / 5; // 0,2 s s16le stereo 48 kHz
            const int highWater = 48000 * 4;           // 0,25 s – darüber wird auf die Wiedergabe gewartet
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
                if (buffer.BufferedBytes == 0) break;

                if (output == null)
                {
                    output = new WaveOut();
                    output.Init(buffer);
                    try { output.Volume = Math.Clamp(_volumePercent / 100f, 0f, 1f); } catch { /* some devices do not support volume */ }
                    lock (_audioLock) { _waveOut = output; }
                    output.Play();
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
                    // Sicherheitsnetz: sollte NAudio die Wiedergabe je beenden (z. B. kurzer Unterlauf), wieder starten.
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
                nextStart = 0; // Hover-Vorschau: Ton läuft wie das Video in einer Schleife weiter
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) Log.Warn("Audio preview failed: " + ex.Message);
        }
        finally
        {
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
