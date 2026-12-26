using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ClipStudio.Core;

/// <summary>
/// Herzstück der App: erfasst Mikrofon, Discord (per Prozess-Loopback) und PC-Audio
/// (alle anderen Prozesse, Discord ausgeschlossen) auf einer gemeinsamen 48-kHz-Timeline.
/// Die Aufnahme läuft dauerhaft in einem Rollpuffer (Standard: letzte 5 Minuten).
/// Auf Knopfdruck (F9) werden die letzten N Minuten als Clip gespeichert, ohne die Aufnahme zu unterbrechen.
/// </summary>
public sealed class AudioEngine : IAsyncDisposable, IDisposable
{
    private const double GapThresholdFrames = 0.04 * AudioConst.SampleRate; // 40 ms
    private const long MinClipLengthFrames = 1L * AudioConst.SampleRate; // 1 s (Tests)
    private const long MaxClipLengthFrames = 120L * AudioConst.FramesPerMinute; // 2 h

    /// <summary>Größe eines Rollpuffer-Chunks (10 Sekunden). Chunks werden ringförmig wiederverwendet/gelöscht.</summary>
    private const long ChunkFrames = 10L * AudioConst.SampleRate;

    /// <summary>Kurze Wartezeit, damit noch eintreffende Audiopakete vor dem Speichern ankommen.</summary>
    private const int SaveDrainDelayMs = 350;

    private static readonly WaveFormat CommonFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioConst.SampleRate, AudioConst.Channels);
    private static readonly double TicksPerFrame = Stopwatch.Frequency / (double)AudioConst.SampleRate;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _finalizeGate = new(1, 1);

    private bool _running;
    private long _t0;
    private long _clipLengthFrames = 5 * AudioConst.FramesPerMinute;
    private DateTime _sessionStartLocal;
    private string _sessionWorkDir = string.Empty;
    private OutputOptions _outputOptions = new();
    private CaptureOptions _captureOptions = new();
    private CaptureMode _captureMode = CaptureMode.Replay;
    private readonly List<VideoCaptureTrack> _videoTracks = [];
    private long _pcSuppressUntilQpc;
    private bool _micGateOpen;
    private float _micGateGain = 1f;
    private float[] _micGateScratch = new float[8192];

    private int _chunkCounter;
    private int _saveCounter;
    private readonly Dictionary<long, ClipSegment> _chunkByIndex = new();
    private readonly List<ClipSegment> _chunks = new();
    private readonly List<Task> _finalizeTasks = new();
    private int _pendingFinalizations;
    private int _completedClips;

    private CaptureStream? _micStream;
    private CaptureStream? _discordStream;
    private CaptureStream? _spotifyStream;
    private CaptureStream? _pcStream;
    private int? _discordPid;
    private int? _spotifyPid;

    private readonly float[] _gains = [1f, 1f, 1f, 1f];
    private readonly float[] _meterPeak = new float[AudioConst.SourceTrackCount];
    private readonly float[] _wavePeak = new float[AudioConst.SourceTrackCount];
    private int _disposed;

    /// <summary>Wird nach erfolgreichem Speichern eines Clips ausgelöst (Hintergrund-Thread).</summary>
    public event Action<ClipResult>? ClipFinalized;

    /// <summary>Wird ausgelöst, wenn ein Clip nicht gespeichert werden konnte (Hintergrund-Thread).</summary>
    public event Action<string, Exception>? ClipFailed;

    /// <summary>Warnungen/Hinweise aus der Aufnahme (Hintergrund-Thread).</summary>
    public event Action<EngineNotice>? Notice;

    public bool IsRunning
    {
        get
        {
            lock (_gate) return _running;
        }
    }

    public int? DiscordPid
    {
        get
        {
            lock (_gate) return _discordPid;
        }
    }

    public int? SpotifyPid
    {
        get
        {
            lock (_gate) return _spotifyPid;
        }
    }

    /// <summary>Liste aller aktiven Aufnahmegeräte (Mikrofone) für die Geräteauswahl.</summary>
    public static List<DeviceInfo> GetCaptureDevices()
    {
        var result = new List<DeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                defaultId = def.ID;
                def.Dispose();
            }
            catch
            {
                // kein Standardgerät
            }

            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                try
                {
                    result.Add(new DeviceInfo
                    {
                        Id = device.ID,
                        Name = device.FriendlyName,
                        IsDefault = string.Equals(device.ID, defaultId, StringComparison.OrdinalIgnoreCase)
                    });
                }
                catch (Exception ex)
                {
                    Log.Warn("Microphone could not be read", ex);
                }
                finally
                {
                    try { device.Dispose(); } catch { /* egal */ }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Microphones could not be enumerated", ex);
        }
        return result;
    }

    public Task StartAsync(CaptureOptions capture, OutputOptions output, CancellationToken ct = default)
        => StartAsync(capture, output, null, CaptureMode.Replay, ct);

    public async Task StartAsync(CaptureOptions capture, OutputOptions output, VideoSettings? video, CaptureMode mode, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_running) throw new InvalidOperationException("A recording is already running.");
            }

            ValidateOutputDirectory(output.OutputDirectory);
            AppPaths.EnsureDirectories();

            var cap = CloneCapture(capture);
            var outOpt = new OutputOptions
            {
                OutputDirectory = Path.GetFullPath(output.OutputDirectory),
                FfmpegPath = output.FfmpegPath,
                FfprobePath = output.FfprobePath,
                AudioCodec = output.AudioCodec,
                AudioBitrateKbps = output.AudioBitrateKbps
            };
            VideoSettings? vset = null;
            if (video != null)
            {
                vset = video.Clone();
                vset.ClipLengthSeconds = Math.Max(1, (int)Math.Round(cap.ClipLengthFrames / (double)AudioConst.SampleRate));
            }

            // Encoder-Erkennung VOR dem Start der Timeline erledigen (kann beim ersten Mal einige Sekunden dauern).
            if (vset is { Enabled: true })
            {
                string probeFfmpeg = outOpt.FfmpegPath ?? FfmpegLocator.Find() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(probeFfmpeg) || !File.Exists(probeFfmpeg))
                    throw new InvalidOperationException("FFmpeg was not found (required for video recording).");
                EncoderDetector.Resolve(probeFfmpeg, vset.Codec, vset.EncoderMode);
            }

            string sessionWork = Path.Combine(AppPaths.WorkRoot, "session_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionWork);

            var warnings = new List<string>();
            var built = new List<CaptureStream>();

            CaptureStream? mic = null, discord = null, spotify = null, pc = null;
            var discordInfo = ProcessDetector.FindDiscord(cap.ProcessNameOverride);
            var spotifyInfo = ProcessDetector.FindSpotify(cap.SpotifyProcessNameOverride);

            if (cap.MicEnabled)
            {
                try
                {
                    mic = BuildMicStream(cap.MicDeviceId);
                    built.Add(mic);
                }
                catch (Exception ex)
                {
                    warnings.Add("Microphone could not be started: " + ex.Message);
                    Log.Error("Microphone stream could not be created", ex);
                }
            }

            if (cap.DiscordEnabled && discordInfo != null)
            {
                try
                {
                    discord = await BuildProcessStreamAsync(TrackKind.Discord, (uint)discordInfo.Pid, ProcessLoopbackMode.IncludeTargetProcessTree).ConfigureAwait(false);
                    built.Add(discord);
                }
                catch (Exception ex)
                {
                    warnings.Add("Discord audio could not be captured: " + ex.Message);
                    Log.Error("Discord stream could not be created", ex);
                }
            }

            if (cap.SpotifyEnabled && spotifyInfo != null)
            {
                try
                {
                    spotify = await BuildProcessStreamAsync(TrackKind.Spotify, (uint)spotifyInfo.Pid, ProcessLoopbackMode.IncludeTargetProcessTree).ConfigureAwait(false);
                    built.Add(spotify);
                }
                catch (Exception ex)
                {
                    warnings.Add("Spotify audio could not be captured: " + ex.Message);
                    Log.Error("Spotify stream could not be created", ex);
                }
            }

            if (cap.PcEnabled)
            {
                uint excludePid = discordInfo != null ? (uint)discordInfo.Pid : 999999u;
                try
                {
                    pc = await BuildProcessStreamAsync(TrackKind.Pc, excludePid, ProcessLoopbackMode.ExcludeTargetProcessTree).ConfigureAwait(false);
                    built.Add(pc);
                }
                catch (Exception ex)
                {
                    Log.Warn("PC process loopback failed, falling back to device loopback", ex);
                    try
                    {
                        pc = BuildRenderLoopbackStream();
                        built.Add(pc);
                        warnings.Add("PC Audio is captured as full device loopback; separating Discord/Spotify is not possible in this mode.");
                    }
                    catch (Exception ex2)
                    {
                        warnings.Add("PC Audio could not be started: " + ex2.Message);
                        Log.Error("PC loopback fallback failed", ex2);
                    }
                }
            }

            if (built.Count == 0)
            {
                TryDeleteDir(sessionWork);
                string msg = "No audio source could be started.";
                if (warnings.Count > 0) msg += " " + string.Join(" ", warnings);
                throw new InvalidOperationException(msg);
            }

            lock (_gate)
            {
                _clipLengthFrames = cap.ClipLengthFrames;
                _captureOptions = cap;
                _outputOptions = outOpt;
                _sessionWorkDir = sessionWork;
                _sessionStartLocal = DateTime.Now;
                _t0 = Stopwatch.GetTimestamp();
                _micGateOpen = false;
                _micGateGain = 1f;
                _discordPid = discordInfo?.Pid;
                _spotifyPid = spotifyInfo?.Pid;
                _captureMode = mode == CaptureMode.Continuous ? CaptureMode.Continuous : CaptureMode.Replay;
                ResetRollingStateLocked();
                _running = true;
            }

            var started = new List<CaptureStream>();
            try
            {
                foreach (var stream in built)
                {
                    try
                    {
                        stream.Start();
                        started.Add(stream);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"{AudioConst.TrackDisplayNames[(int)stream.Track]} could not be started: {ex.Message}");
                        Log.Error("Stream start failed: " + stream.Track, ex);
                        stream.Dispose();
                    }
                }

                if (started.Count == 0)
                {
                    string msg = "No audio source could be started.";
                    if (warnings.Count > 0) msg += " " + string.Join(" ", warnings);
                    throw new InvalidOperationException(msg);
                }

                _micStream = started.FirstOrDefault(s => s.Track == TrackKind.Mic);
                _discordStream = started.FirstOrDefault(s => s.Track == TrackKind.Discord);
                _spotifyStream = started.FirstOrDefault(s => s.Track == TrackKind.Spotify);
                _pcStream = started.FirstOrDefault(s => s.Track == TrackKind.Pc);

                if (vset is { Enabled: true })
                {
                    var startedVideo = await StartVideoTracksAsync(vset, _captureMode, sessionWork).ConfigureAwait(false);
                    _videoTracks.Clear();
                    _videoTracks.AddRange(startedVideo);
                }
            }
            catch
            {
                foreach (var stream in started) stream.StopAndDispose();
                foreach (var stream in built) if (!started.Contains(stream)) stream.Dispose();
                ResetAfterFailedStart(sessionWork);
                throw;
            }

            Log.Info($"Recording started: mode={_captureMode}, microphone={(mic != null)}, DiscordPID={(discordInfo != null ? discordInfo.Pid.ToString() : "-")}, SpotifyPID={(spotifyInfo != null ? spotifyInfo.Pid.ToString() : "-")}, PC={(pc != null)}, video={_videoTracks.Count} track(s), clip length={cap.ClipLengthFrames / (double)AudioConst.SampleRate:F1}s");
            foreach (var w in warnings) EmitNotice(EngineNoticeLevel.Warning, w);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private void ResetAfterFailedStart(string sessionWork)
    {
        lock (_gate)
        {
            _running = false;
            _videoTracks.Clear();
            _pcSuppressUntilQpc = 0;
            DiscardAllChunksLocked();
        }
        TryDeleteDir(sessionWork);
    }

    private void ResetRollingStateLocked()
    {
        DiscardAllChunksLocked();
        _chunkCounter = 0;
        _saveCounter = 0;
        _pendingFinalizations = 0;
        _completedClips = 0;
        _finalizeTasks.Clear();
        _videoTracks.Clear();
        _pcSuppressUntilQpc = 0;
        Array.Clear(_meterPeak);
        Array.Clear(_wavePeak);
    }

    private void DiscardAllChunksLocked()
    {
        foreach (var chunk in _chunks)
        {
            chunk.Accepting = false;
            chunk.Discard();
        }
        _chunks.Clear();
        _chunkByIndex.Clear();
    }

    /// <summary>
    /// Speichert die letzten _clipLengthFrames (Standard: 5 Minuten; bei kürzerer Aufnahme alles seit Start)
    /// als Clip. Die Daueraufnahme läuft dabei ohne Unterbrechung weiter.
    /// </summary>
    public bool SaveReplayClipNow()
    {
        lock (_gate)
        {
            if (!_running || _captureMode != CaptureMode.Replay) return false;

            long press = CurrentTimelineFrameLocked();
            ClipSaveJob job;
            long start, end;
            if (_videoTracks.Count == 0)
            {
                end = press;
                start = Math.Max(0, end - _clipLengthFrames);
                if (end - start < AudioConst.MinClipFrames) return false;
                job = CreateSaveJobLocked(start, end);
                job.Title = "Audio";
            }
            else
            {
                var snaps = new List<VideoClipSnapshot>();
                foreach (var track in _videoTracks)
                {
                    var snap = track.CreateSnapshot(press);
                    if (snap == null) return false; // Video noch nicht bereit
                    snaps.Add(snap);
                }
                start = Math.Max(0, snaps.Min(s => s.StartFrame));
                end = Math.Min(press, snaps.Min(s => s.EndFrame));
                if (end - start < AudioConst.MinClipFrames) return false;
                job = CreateSaveJobLocked(start, end);
                job.VideoSnapshots = snaps;
                job.Title = ClipNaming.BuildMonitorTitle(snaps.Select(s => s.MonitorLabel));
            }

            job.Mode = "replay";
            QueueFinalizeLocked(job, SaveDrainDelayMs);
            Log.Info($"Replay clip requested: {(start / (double)AudioConst.SampleRate):F2}s to {(end / (double)AudioConst.SampleRate):F2}s ({(end - start) / (double)AudioConst.SampleRate:F2}s), video={job.VideoSnapshots.Count}, title='{job.Title}'");
            return true;
        }
    }

    /// <summary>Blendet die PC-Audio-Aufnahme kurz aus (damit der Clip-Sound nicht in der PC-Spur landet).</summary>
    public void SuppressPcCapture(double seconds)
    {
        long until = Stopwatch.GetTimestamp() + (long)(Math.Clamp(seconds, 0.0, 3.0) * Stopwatch.Frequency);
        lock (_gate) { _pcSuppressUntilQpc = Math.Max(_pcSuppressUntilQpc, until); }
    }

    public LiveStatus GetLiveStatus()
    {
        lock (_gate)
        {
            long ramBytes = 0;
            foreach (var chunk in _chunks) ramBytes += chunk.GetMemoryAllocatedBytes();
            foreach (var vt in _videoTracks)
            {
                try { ramBytes += vt.GetStats().Bytes; } catch { /* egal */ }
            }

            if (!_running)
            {
                return new LiveStatus
                {
                    IsRunning = false,
                    CompletedClips = _completedClips,
                    PendingFinalizations = _pendingFinalizations,
                    DiscordPid = _discordPid,
                    SpotifyPid = _spotifyPid,
                    RamBytes = ramBytes
                };
            }

            long now = CurrentTimelineFrameLocked();
            CleanupChunksLocked(now);

            long buffered = Math.Min(now, _clipLengthFrames);
            return new LiveStatus
            {
                IsRunning = true,
                IsContinuous = _captureMode == CaptureMode.Continuous,
                RecordedFrames = now,
                CurrentClipElapsedFrames = buffered,
                CurrentClipLengthFrames = _clipLengthFrames,
                NextClipInFrames = Math.Max(0, _clipLengthFrames - buffered),
                ActiveClipNumber = 0,
                CompletedClips = _completedClips,
                PendingFinalizations = _pendingFinalizations,
                DiscordPid = _discordPid,
                SpotifyPid = _spotifyPid,
                RamBytes = ramBytes,
                VideoTrackCount = _videoTracks.Count
            };
        }
    }

    public MeterSnapshot ConsumeMeters()
    {
        lock (_gate)
        {
            var meter = new float[AudioConst.SourceTrackCount];
            var wave = new float[AudioConst.SourceTrackCount];
            for (int i = 0; i < AudioConst.SourceTrackCount; i++)
            {
                meter[i] = _meterPeak[i];
                wave[i] = _wavePeak[i];
                _meterPeak[i] = 0f;
                _wavePeak[i] = 0f;
            }
            return new MeterSnapshot(meter, wave);
        }
    }

    public void SetGains(float mic, float discord, float spotify, float pc)
    {
        lock (_gate)
        {
            _gains[(int)TrackKind.Mic] = ClampGain(mic);
            _gains[(int)TrackKind.Discord] = ClampGain(discord);
            _gains[(int)TrackKind.Spotify] = ClampGain(spotify);
            _gains[(int)TrackKind.Pc] = ClampGain(pc);
        }
    }

    /// <summary>
    /// Stellt die Prozessquellen um, wenn Discord gestartet, beendet oder neu gestartet wurde.
    /// Die Aufnahme läuft dabei ohne Unterbrechung der Timeline weiter.
    /// </summary>
    public async Task<bool> SwitchDiscordTargetAsync(DiscordProcessInfo? info)
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            CaptureOptions cap;
            int? oldPid;
            lock (_gate)
            {
                if (!_running)
                {
                    _discordPid = info?.Pid;
                    return false;
                }
                oldPid = _discordPid;
                cap = _captureOptions;
            }

            if (oldPid == info?.Pid) return false;

            bool needDiscord = cap.DiscordEnabled && info != null;
            bool needPc = cap.PcEnabled;
            bool expectAny = needDiscord || needPc;

            if (!expectAny)
            {
                CaptureStream? oldD, oldP;
                lock (_gate)
                {
                    oldD = _discordStream;
                    oldP = _pcStream;
                    _discordStream = null;
                    _pcStream = null;
                    _discordPid = info?.Pid;
                }
                try { oldD?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Old Discord stream could not be stopped", ex); }
                try { oldP?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Old PC stream could not be stopped", ex); }
                Log.Info($"Discord target updated: {oldPid?.ToString() ?? "none"} -> {info?.Pid.ToString() ?? "none"}");
                return true;
            }

            var warnings = new List<string>();
            CaptureStream? newDiscord = null, newPc = null;

            if (needDiscord)
            {
                try
                {
                    newDiscord = await BuildProcessStreamAsync(TrackKind.Discord, (uint)info!.Pid, ProcessLoopbackMode.IncludeTargetProcessTree).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    warnings.Add("Discord audio could not be connected: " + ex.Message);
                    Log.Error("Discord stream (switch) failed", ex);
                }
            }

            if (needPc)
            {
                uint excludePid = info != null ? (uint)info.Pid : 999999u;
                try
                {
                    newPc = await BuildProcessStreamAsync(TrackKind.Pc, excludePid, ProcessLoopbackMode.ExcludeTargetProcessTree).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Warn("PC process loopback (switch) failed, falling back to device loopback", ex);
                    try
                    {
                        newPc = BuildRenderLoopbackStream();
                        warnings.Add("PC Audio is temporarily captured as full device loopback.");
                    }
                    catch (Exception ex2)
                    {
                        warnings.Add("PC Audio could not be reconnected: " + ex2.Message);
                        Log.Error("PC fallback (switch) failed", ex2);
                    }
                }
            }

            var started = new List<CaptureStream>();
            if (newDiscord != null)
            {
                try { newDiscord.Start(); started.Add(newDiscord); }
                catch (Exception ex) { warnings.Add("Discord audio could not be started: " + ex.Message); newDiscord.Dispose(); newDiscord = null; }
            }
            if (newPc != null)
            {
                try { newPc.Start(); started.Add(newPc); }
                catch (Exception ex) { warnings.Add("PC Audio could not be started: " + ex.Message); newPc.Dispose(); newPc = null; }
            }

            if (started.Count == 0)
            {
                foreach (var w in warnings) EmitNotice(EngineNoticeLevel.Warning, w);
                return false;
            }

            CaptureStream? oldDiscord, oldPc;
            bool stateOk;
            lock (_gate)
            {
                stateOk = _running;
                if (stateOk)
                {
                    oldDiscord = _discordStream;
                    oldPc = _pcStream;
                    _discordStream = newDiscord;
                    _pcStream = newPc;
                    _discordPid = info?.Pid;
                }
                else
                {
                    oldDiscord = null;
                    oldPc = null;
                }
            }

            if (!stateOk)
            {
                foreach (var s in started) s.StopAndDispose();
                foreach (var w in warnings) EmitNotice(EngineNoticeLevel.Warning, w);
                return false;
            }

            try { oldDiscord?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Old Discord stream could not be stopped", ex); }
            try { oldPc?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Old PC stream could not be stopped", ex); }

            Log.Info($"Prozessquellen umgestellt: DiscordPID {oldPid?.ToString() ?? "keiner"} -> {info?.Pid.ToString() ?? "keiner"}");
            foreach (var w in warnings) EmitNotice(EngineNoticeLevel.Warning, w);
            return true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Switches the Spotify process-loopback stream when Spotify starts, closes or restarts. The timeline keeps
    /// running; PC Audio continues to capture all other processes (the Spotify stem is subtracted at finalization).
    /// </summary>
    public async Task<bool> SwitchSpotifyTargetAsync(DiscordProcessInfo? info)
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            CaptureOptions cap;
            int? oldPid;
            lock (_gate)
            {
                if (!_running)
                {
                    _spotifyPid = info?.Pid;
                    return false;
                }
                oldPid = _spotifyPid;
                cap = _captureOptions;
            }
            if (oldPid == info?.Pid) return false;

            bool needSpotify = cap.SpotifyEnabled && info != null;
            if (!needSpotify)
            {
                CaptureStream? oldS;
                lock (_gate)
                {
                    oldS = _spotifyStream;
                    _spotifyStream = null;
                    _spotifyPid = info?.Pid;
                }
                try { oldS?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Old Spotify stream could not be stopped", ex); }
                Log.Info($"Spotify target updated: {oldPid?.ToString() ?? "none"} -> {info?.Pid.ToString() ?? "none"}");
                return true;
            }

            CaptureStream? newSpotify = null;
            try
            {
                newSpotify = await BuildProcessStreamAsync(TrackKind.Spotify, (uint)info!.Pid, ProcessLoopbackMode.IncludeTargetProcessTree).ConfigureAwait(false);
                newSpotify.Start();
            }
            catch (Exception ex)
            {
                Log.Warn("Spotify stream (switch) failed: " + ex.Message, ex);
                try { newSpotify?.Dispose(); } catch { /* ignore */ }
                EmitNotice(EngineNoticeLevel.Warning, "Spotify audio could not be connected: " + ex.Message);
                return false;
            }

            CaptureStream? oldSpotify;
            bool stateOk;
            lock (_gate)
            {
                stateOk = _running;
                if (stateOk)
                {
                    oldSpotify = _spotifyStream;
                    _spotifyStream = newSpotify;
                    _spotifyPid = info.Pid;
                }
                else
                {
                    oldSpotify = null;
                }
            }
            if (!stateOk)
            {
                try { newSpotify.StopAndDispose(); } catch { /* ignore */ }
                return false;
            }
            try { oldSpotify?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Old Spotify stream could not be stopped", ex); }
            Log.Info($"Spotify target updated: {oldPid?.ToString() ?? "none"} -> {info.Pid}");
            return true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool continuous;
            lock (_gate)
            {
                if (!_running) return;
                continuous = _captureMode == CaptureMode.Continuous;
            }

            var streams = new List<CaptureStream?> { _micStream, _discordStream, _spotifyStream, _pcStream };
            _micStream = null;
            _discordStream = null;
            _spotifyStream = null;
            _pcStream = null;
            foreach (var stream in streams)
            {
                if (stream == null) continue;
                try { stream.StopAndDispose(); }
                catch (Exception ex) { Log.Warn("Stream could not be stopped cleanly", ex); }
            }

            // Letzte Audiopakete aus den Capture-Threads verarbeiten lassen.
            await Task.Delay(40).ConfigureAwait(false);

            List<VideoCaptureTrack> videoTracks;
            lock (_gate)
            {
                videoTracks = [.. _videoTracks];
                _videoTracks.Clear();
            }
            foreach (var vt in videoTracks)
            {
                try { await vt.StopAsync().ConfigureAwait(false); }
                catch (Exception ex) { Log.Warn("Video track could not be stopped cleanly", ex); }
            }

            Task[] pending;
            lock (_gate)
            {
                if (continuous)
                {
                    long stopFrame = CurrentTimelineFrameLocked();
                    var snaps = new List<VideoClipSnapshot>();
                    foreach (var vt in videoTracks)
                    {
                        try
                        {
                            var snap = vt.CreateSnapshot(stopFrame);
                            if (snap != null) snaps.Add(snap);
                        }
                        catch (Exception ex) { Log.Warn("Video snapshot (continuous recording) failed", ex); }
                    }
                    long start = 0, end = stopFrame;
                    if (snaps.Count > 0)
                    {
                        start = Math.Max(0, snaps.Min(s => s.StartFrame));
                        end = Math.Min(stopFrame, snaps.Min(s => s.EndFrame));
                    }
                    if (end - start >= AudioConst.MinClipFrames)
                    {
                        var job = CreateSaveJobLocked(start, end);
                        job.VideoSnapshots = snaps;
                        job.Mode = "continuous";
                        job.Title = snaps.Count > 0 ? ClipNaming.BuildMonitorTitle(snaps.Select(s => s.MonitorLabel)) : "Audio";
                        QueueFinalizeLocked(job, 0);
                    }
                    else
                    {
                        Log.Warn("Continuous recording was too short – no clip saved.");
                    }
                }

                _running = false;
                pending = _finalizeTasks.Where(t => !t.IsCompleted).ToArray();
                _finalizeTasks.Clear();
            }

            if (pending.Length > 0)
            {
                try { await Task.WhenAll(pending).ConfigureAwait(false); }
                catch (Exception ex) { Log.Error("Error while waiting for clip finalization", ex); }
            }

            foreach (var vt in videoTracks)
            {
                try { vt.Dispose(); } catch { /* egal */ }
            }

            lock (_gate)
            {
                DiscardAllChunksLocked();
            }

            string workDir = _sessionWorkDir;
            if (!string.IsNullOrWhiteSpace(workDir)) TryDeleteDir(workDir);

            Log.Info(continuous ? $"Continuous recording stopped, saved clips: {_completedClips}" : $"Clip buffer stopped, saved clips: {_completedClips}");
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Startet eine rein synthetische Testsitzung ohne Audiohardware (nur für automatisierte Tests).
    /// Es wird keinerlei Audio ausgegeben oder aufgenommen.
    /// </summary>
    internal async Task StartSyntheticAsync(CaptureOptions capture, OutputOptions output)
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_running) throw new InvalidOperationException("A recording is already running.");
            }

            ValidateOutputDirectory(output.OutputDirectory);
            AppPaths.EnsureDirectories();

            var cap = CloneCapture(capture);
            var outOpt = new OutputOptions
            {
                OutputDirectory = Path.GetFullPath(output.OutputDirectory),
                FfmpegPath = output.FfmpegPath,
                FfprobePath = output.FfprobePath,
                AudioCodec = output.AudioCodec,
                AudioBitrateKbps = output.AudioBitrateKbps
            };
            string sessionWork = Path.Combine(AppPaths.WorkRoot, "session_synthetic_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionWork);

            lock (_gate)
            {
                _clipLengthFrames = cap.ClipLengthFrames;
                _captureOptions = cap;
                _outputOptions = outOpt;
                _sessionWorkDir = sessionWork;
                _sessionStartLocal = DateTime.Now;
                _t0 = Stopwatch.GetTimestamp();
                _discordPid = null;
                _spotifyPid = null;
                _captureMode = CaptureMode.Replay;
                ResetRollingStateLocked();
                _running = true;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    internal readonly record struct BufferDebugStats(int ChunkCount, int PinnedChunks, long WorkBytes);

    /// <summary>Nur für Tests: gibt Auskunft über den aktuellen Rollpuffer (Anzahl Chunks, Pins, Bytes).</summary>
    internal BufferDebugStats GetDebugBufferStats()
    {
        lock (_gate)
        {
            int pinned = 0;
            long bytes = 0;
            foreach (var chunk in _chunks)
            {
                if (chunk.PinCount > 0) pinned++;
                if (chunk.MemoryBacked)
                {
                    bytes += chunk.GetMemoryAllocatedBytes();
                }
                else
                {
                    foreach (var raw in chunk.RawPaths)
                    {
                        try { if (File.Exists(raw)) bytes += new FileInfo(raw).Length; }
                        catch { /* egal */ }
                    }
                }
            }
            return new BufferDebugStats(_chunks.Count, pinned, bytes);
        }
    }

    /// <summary>Speist synthetische Float32-Stereo-Frames an einer absoluten Timeline-Position ein (nur Tests).</summary>
    internal void InjectSyntheticAtFrame(TrackKind track, long startFrame, ReadOnlySpan<float> stereoFrames)
    {
        int frames = stereoFrames.Length / 2;
        if (frames <= 0) return;

        float peak = 0f;
        for (int i = 0; i < frames * 2; i++)
        {
            float a = Math.Abs(stereoFrames[i]);
            if (a > peak) peak = a;
        }

        lock (_gate)
        {
            if (!_running) return;
            int t = (int)track;
            if (peak > _meterPeak[t]) _meterPeak[t] = peak;
            if (peak > _wavePeak[t]) _wavePeak[t] = peak;
            RouteFramesLocked(track, startFrame, stereoFrames);
        }
    }

    private async Task<List<VideoCaptureTrack>> StartVideoTracksAsync(VideoSettings video, CaptureMode mode, string sessionWork)
    {
        string ffmpeg = _outputOptions.FfmpegPath ?? FfmpegLocator.Find() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("FFmpeg was not found (required for video recording).");
        var monitors = DxgiMonitorEnumerator.GetMonitors();
        var selected = monitors.Where(m => video.MonitorIndices.Contains(m.Index))
            .OrderBy(m => m.IsPrimary ? 0 : 1).ThenBy(m => m.Index).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("Video is enabled, but no monitor is selected.");
        bool continuous = mode == CaptureMode.Continuous;
        var tasks = selected.Select(mon => StartOneVideoTrackAsync(mon, video, ffmpeg, sessionWork, continuous)).ToList();
        try
        {
            var arr = await Task.WhenAll(tasks).ConfigureAwait(false);
            return [.. arr];
        }
        catch
        {
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* Fehler bereits behandelt */ }
            foreach (var t in tasks) if (t.Status == TaskStatus.RanToCompletion) { try { t.Result.Dispose(); } catch { /* egal */ } }
            throw;
        }
    }

    private async Task<VideoCaptureTrack> StartOneVideoTrackAsync(MonitorInfo mon, VideoSettings video, string ffmpeg, string sessionWork, bool continuous)
    {
        var (w, h) = QualityAdvisor.GetOutputSize(mon, video.Scale);
        double mbps = QualityAdvisor.GetBitrateMbps(video.Codec, video.Preset, video.CustomBitrateMbps, w, h, video.Fps);
        EncoderChoice choice = EncoderDetector.Resolve(ffmpeg, video.Codec, video.EncoderMode);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var track = new VideoCaptureTrack(_t0, mon, video, choice, w, h, mbps, sessionWork, continuous, OnVideoError);
            try
            {
                track.Start(ffmpeg);
                await track.WaitUntilReadyAsync(15000).ConfigureAwait(false);
                Log.Info($"Video track started: {mon.Label} {w}x{h}@{video.Fps} {choice.Name} {mbps:0.0} Mbit/s (continuous={continuous})");
                return track;
            }
            catch (Exception ex) when (attempt == 0 && video.EncoderMode == EncoderMode.Auto && choice.Hardware)
            {
                Log.Warn($"Hardware encoder {choice.Name} failed on {mon.Label} – falling back to software: {ex.Message}");
                track.Dispose();
                choice = EncoderDetector.Resolve(ffmpeg, video.Codec, EncoderMode.Software);
            }
            catch
            {
                track.Dispose();
                throw;
            }
        }
        throw new InvalidOperationException("Video could not be started.");
    }

    private void OnVideoError(string message, Exception? ex)
    {
        bool running;
        lock (_gate) running = _running;
        if (!running) return;
        Log.Error("Videoaufnahme: " + message, ex);
        EmitNotice(EngineNoticeLevel.Error, message, ex);
    }

    private void CleanupChunksLocked(long? nowFrame = null)
    {
        if (_captureMode == CaptureMode.Continuous) return; // Daueraufnahme behält alle Chunks bis zum Stopp
        long now = nowFrame ?? CurrentTimelineFrameLocked();
        long cutoff = now - (_clipLengthFrames + 15L * AudioConst.SampleRate); // Puffer + Reserve für Video-GOPs
        if (cutoff <= 0) return;

        for (int i = _chunks.Count - 1; i >= 0; i--)
        {
            var chunk = _chunks[i];
            if (chunk.PinCount > 0) continue;
            if (!chunk.EndFrame.HasValue) continue;
            if (chunk.EndFrame.Value <= cutoff)
            {
                _chunks.RemoveAt(i);
                _chunkByIndex.Remove(chunk.StartFrame / ChunkFrames);
                chunk.Accepting = false;
                chunk.Discard();
            }
        }
    }

    private ClipSegment GetOrCreateChunkLocked(long chunkIndex)
    {
        if (_chunkByIndex.TryGetValue(chunkIndex, out var existing)) return existing;
        long start = chunkIndex * ChunkFrames;
        bool memoryBacked = _captureMode != CaptureMode.Continuous;
        var chunk = new ClipSegment(++_chunkCounter, start, _sessionStartLocal, _sessionWorkDir, memoryBacked, memoryBacked ? ChunkFrames : 0)
        {
            EndFrame = start + ChunkFrames,
            Accepting = true
        };
        _chunkByIndex[chunkIndex] = chunk;
        _chunks.Add(chunk);
        return chunk;
    }

    private ClipSaveJob CreateSaveJobLocked(long startFrame, long endFrame)
    {
        int index = ++_saveCounter;
        var slices = new List<ChunkSlice>();
        long firstChunk = startFrame / ChunkFrames;
        long lastChunk = (endFrame - 1) / ChunkFrames;
        for (long ci = firstChunk; ci <= lastChunk; ci++)
        {
            long chunkStart = ci * ChunkFrames;
            long sliceStart = Math.Max(startFrame, chunkStart);
            long sliceEnd = Math.Min(endFrame, chunkStart + ChunkFrames);
            if (sliceEnd <= sliceStart) continue;
            _chunkByIndex.TryGetValue(ci, out var chunk);
            if (chunk != null)
            {
                chunk.PinCount++;
            }
            slices.Add(new ChunkSlice(chunk, sliceStart, (int)(sliceEnd - sliceStart)));
        }
        return new ClipSaveJob(index, startFrame, endFrame, _sessionStartLocal, _sessionWorkDir, slices);
    }

    private void QueueFinalizeLocked(ClipSaveJob job, int drainDelayMs)
    {
        _pendingFinalizations++;
        _finalizeTasks.Add(Task.Run(() => FinalizeJobAsync(job, drainDelayMs)));
        if (_finalizeTasks.Count > 64)
        {
            _finalizeTasks.RemoveAll(t => t.IsCompleted);
        }
    }

    private async Task FinalizeJobAsync(ClipSaveJob job, int drainDelayMs)
    {
        bool entered = false;
        try
        {
            if (drainDelayMs > 0)
            {
                await Task.Delay(drainDelayMs).ConfigureAwait(false);
            }

            // Schreibpuffer der benoetigten Chunks sichtbar machen.
            lock (_gate)
            {
                FlushJobChunksLocked(job);
            }

            await _finalizeGate.WaitAsync().ConfigureAwait(false);
            entered = true;

            lock (_gate)
            {
                FlushJobChunksLocked(job);
            }

            float[] gains;
            OutputOptions outOpt;
            string? ffmpegPath;
            bool separateSpotify;
            lock (_gate)
            {
                gains = [_gains[0], _gains[1], _gains[2], _gains[3]];
                outOpt = _outputOptions;
                ffmpegPath = _outputOptions.FfmpegPath;
                separateSpotify = _captureOptions.SpotifyEnabled;
            }

            ffmpegPath ??= FfmpegLocator.Find();
            var result = await ClipFinalizer.FinalizeAsync(job, outOpt.OutputDirectory, gains, outOpt, ffmpegPath ?? string.Empty, separateSpotify).ConfigureAwait(false);

            lock (_gate)
            {
                _pendingFinalizations = Math.Max(0, _pendingFinalizations - 1);
                _completedClips++;
            }

            Log.Info($"Clip saved: {result.MkvPath} ({result.DurationSeconds:F2}s, {result.SizeBytes / 1024.0 / 1024.0:F1} MB)" + (result.Warning != null ? " | note: " + result.Warning : string.Empty));
            try { job.DiscardTemp(); } catch { /* egal */ }
            try { ClipFinalized?.Invoke(result); } catch (Exception ex) { Log.Error("Error in ClipFinalized event", ex); }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _pendingFinalizations = Math.Max(0, _pendingFinalizations - 1);
            }
            Log.Error($"Clip finalization failed (job {job.Index})", ex);
            try { job.DiscardTemp(); } catch { /* egal */ }
            try { ClipFailed?.Invoke($"Clip {job.Index}", ex); } catch (Exception eventEx) { Log.Error("Error in ClipFailed event", eventEx); }
        }
        finally
        {
            lock (_gate)
            {
                foreach (var slice in job.Slices)
                {
                    if (slice.Chunk != null) slice.Chunk.PinCount = Math.Max(0, slice.Chunk.PinCount - 1);
                }
                CleanupChunksLocked();
            }
            if (entered) _finalizeGate.Release();
        }
    }

    private void FlushJobChunksLocked(ClipSaveJob job)
    {
        foreach (var slice in job.Slices)
        {
            slice.Chunk?.FlushStreams();
        }
    }

    private void OnStreamPcm(CaptureStream stream, ReadOnlySpan<float> samples, AudioClientBufferFlags flags, long qpcPosition)
    {
        int frames = samples.Length / 2;
        if (frames <= 0) return;

        float peak = 0f;
        int sampleCount = frames * 2;
        for (int i = 0; i < sampleCount; i++)
        {
            float a = Math.Abs(samples[i]);
            if (a > peak) peak = a;
        }
        if (float.IsNaN(peak) || float.IsInfinity(peak)) peak = 0f;

        lock (_gate)
        {
            if (!_running) return;
            int t = (int)stream.Track;
            if (t == (int)TrackKind.Pc && _pcSuppressUntilQpc > 0)
            {
                if (Stopwatch.GetTimestamp() < _pcSuppressUntilQpc) return;
                _pcSuppressUntilQpc = 0;
            }
            if (peak > _meterPeak[t]) _meterPeak[t] = peak;
            if (peak > _wavePeak[t]) _wavePeak[t] = peak;
            if (stream.Track == TrackKind.Mic && _captureOptions.MicNoiseGate)
                samples = ApplyMicNoiseGate(samples);
            RoutePacketLocked(stream.Timeline, qpcPosition, samples, frames);
        }
    }

    /// <summary>
    /// Simple noise gate for the microphone stem: opens above -42 dBFS, closes below -52 dBFS (hysteresis) with a
    /// fast 8 ms attack and a smooth 160 ms release, so background noise in speech pauses is muted without clipping words.
    /// </summary>
    private ReadOnlySpan<float> ApplyMicNoiseGate(ReadOnlySpan<float> samples)
    {
        int frames = samples.Length / 2;
        if (frames <= 0) return samples;
        float peak = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float a = Math.Abs(samples[i]);
            if (a > peak) peak = a;
        }
        float db = peak > 1e-6f ? 20f * MathF.Log10(peak) : -120f;
        float openDb = Math.Clamp(_captureOptions.MicNoiseGateThresholdDb, -70, -5);
        float closeDb = openDb - 10f;
        if (db >= openDb) _micGateOpen = true;
        else if (db <= closeDb) _micGateOpen = false;
        float dt = frames / (float)AudioConst.SampleRate;
        float target = _micGateOpen ? 1f : 0f;
        float tau = _micGateOpen ? 0.008f : 0.160f;
        float coeff = 1f - MathF.Exp(-dt / tau);
        _micGateGain += (target - _micGateGain) * coeff;
        if (_micGateGain >= 0.999f) return samples;
        if (_micGateScratch.Length < samples.Length) _micGateScratch = new float[Math.Max(samples.Length, _micGateScratch.Length * 2)];
        if (_micGateGain <= 0.0005f)
        {
            _micGateScratch.AsSpan(0, samples.Length).Clear();
        }
        else
        {
            float g = _micGateGain;
            for (int i = 0; i < samples.Length; i++) _micGateScratch[i] = samples[i] * g;
        }
        return _micGateScratch.AsSpan(0, samples.Length);
    }

    private void OnStreamError(CaptureStream stream, Exception ex)
    {
        bool running;
        lock (_gate) running = _running;
        if (!running) return;
        Log.Error("Capture stream ended unexpectedly: " + stream.Track, ex);
        EmitNotice(EngineNoticeLevel.Error, $"{AudioConst.TrackDisplayNames[(int)stream.Track]}: recording interrupted – {ex.Message}", ex);
    }

    private void RoutePacketLocked(SourceTimeline src, long qpc, ReadOnlySpan<float> samples, int frames)
    {
        int offset = 0;
        long startAbs;
        bool hasQpc = qpc > 0;

        if (!src.Anchored)
        {
            long pos = hasQpc ? FrameAtQpcLocked(qpc) : CurrentTimelineFrameLocked();
            if (pos < 0)
            {
                long drop = -pos;
                if (drop >= frames) return;
                offset = (int)drop;
                pos = 0;
            }
            src.Anchored = true;
            src.NextFrame = pos;
            startAbs = pos;
            src.ExpectedQpcTicks = (hasQpc ? qpc : Stopwatch.GetTimestamp()) + frames * TicksPerFrame;
        }
        else
        {
            startAbs = src.NextFrame;
            if (hasQpc)
            {
                long expected = (long)Math.Round(src.ExpectedQpcTicks);
                double deltaFrames = (qpc - expected) * (double)AudioConst.SampleRate / Stopwatch.Frequency;
                if (deltaFrames > GapThresholdFrames)
                {
                    startAbs = src.NextFrame + (long)Math.Round(deltaFrames);
                }
                else if (deltaFrames < -GapThresholdFrames)
                {
                    long skip = (long)Math.Round(-deltaFrames);
                    if (skip >= frames)
                    {
                        src.ExpectedQpcTicks = qpc + frames * TicksPerFrame;
                        return;
                    }
                    offset = (int)skip;
                }
                src.ExpectedQpcTicks = qpc + frames * TicksPerFrame;
            }
            else
            {
                src.ExpectedQpcTicks += frames * TicksPerFrame;
            }
        }

        int outFrames = frames - offset;
        if (outFrames <= 0) return;
        RouteFramesLocked(src.Track, startAbs, samples.Slice(offset * 2, outFrames * 2));
        src.NextFrame = startAbs + outFrames;
    }

    private void RouteFramesLocked(TrackKind track, long startAbs, ReadOnlySpan<float> samples)
    {
        int total = samples.Length / 2;
        int off = 0;
        long cur = startAbs;

        while (off < total)
        {
            if (cur < 0)
            {
                int skip = (int)Math.Min(total - off, -cur);
                cur += skip;
                off += skip;
                continue;
            }

            long chunkIndex = cur / ChunkFrames;
            long chunkStart = chunkIndex * ChunkFrames;
            long chunkEnd = chunkStart + ChunkFrames;
            int take = (int)Math.Min(chunkEnd - cur, total - off);
            if (take <= 0) return;

            var chunk = GetOrCreateChunkLocked(chunkIndex);
            chunk.Write(track, cur, samples.Slice(off * 2, take * 2));
            cur += take;
            off += take;
        }

        CleanupChunksLocked();
    }

    private long FrameAtQpcLocked(long qpc)
    {
        return (long)Math.Round((qpc - _t0) * (double)AudioConst.SampleRate / Stopwatch.Frequency);
    }

    private long CurrentTimelineFrameLocked()
    {
        long frame = FrameAtQpcLocked(Stopwatch.GetTimestamp());
        return frame < 0 ? 0 : frame;
    }

    private CaptureStream BuildMicStream(string? micDeviceId)
    {
        var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(micDeviceId))
            {
                try
                {
                    var found = enumerator.GetDevice(micDeviceId);
                    if (found.State == DeviceState.Active)
                    {
                        device = found;
                    }
                    else
                    {
                        found.Dispose();
                    }
                }
                catch
                {
                    device = null;
                }
            }

            if (device == null)
            {
                try
                {
                    device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                }
                catch
                {
                    device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                }
            }

            var recorder = new WasapiRecorderBuilder()
                .WithDevice(device)
                .WithFormat(CommonFormat)
                .WithBufferLength(50)
                .Build();
            return new CaptureStream(this, TrackKind.Mic, recorder, [device, enumerator]);
        }
        catch
        {
            try { device?.Dispose(); } catch { /* egal */ }
            try { enumerator.Dispose(); } catch { /* egal */ }
            throw;
        }
    }

    private async Task<CaptureStream> BuildProcessStreamAsync(TrackKind track, uint pid, ProcessLoopbackMode mode)
    {
        var recorder = await new WasapiRecorderBuilder()
            .WithProcessLoopback(pid, mode)
            .WithFormat(CommonFormat)
            .WithBufferLength(50)
            .BuildAsync()
            .ConfigureAwait(false);
        return new CaptureStream(this, track, recorder);
    }

    private CaptureStream BuildRenderLoopbackStream()
    {
        var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        try
        {
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var recorder = new WasapiRecorderBuilder()
                .WithDevice(device)
                .WithLoopbackCapture()
                .WithFormat(CommonFormat)
                .WithBufferLength(50)
                .Build();
            return new CaptureStream(this, TrackKind.Pc, recorder, [device, enumerator]);
        }
        catch
        {
            try { device?.Dispose(); } catch { /* egal */ }
            try { enumerator.Dispose(); } catch { /* egal */ }
            throw;
        }
    }

    private void EmitNotice(EngineNoticeLevel level, string message, Exception? ex = null)
    {
        try { Notice?.Invoke(new EngineNotice(level, message, ex)); } catch { /* egal */ }
    }

    private static CaptureOptions CloneCapture(CaptureOptions c)
    {
        return new CaptureOptions
        {
            MicDeviceId = c.MicDeviceId,
            MicEnabled = c.MicEnabled,
            DiscordEnabled = c.DiscordEnabled,
            SpotifyEnabled = c.SpotifyEnabled,
            PcEnabled = c.PcEnabled,
            MicNoiseGate = c.MicNoiseGate,
            MicNoiseGateThresholdDb = c.MicNoiseGateThresholdDb,
            ProcessNameOverride = c.ProcessNameOverride,
            SpotifyProcessNameOverride = c.SpotifyProcessNameOverride,
            ClipLengthFrames = ClampClipLength(c.ClipLengthFrames)
        };
    }

    private static long ClampClipLength(long frames)
    {
        if (frames <= 0) return 5 * AudioConst.FramesPerMinute;
        return Math.Clamp(frames, MinClipLengthFrames, MaxClipLengthFrames);
    }

    private static float ClampGain(float g)
    {
        if (float.IsNaN(g) || float.IsInfinity(g)) return 1f;
        return Math.Clamp(g, 0f, 2f);
    }

    private static void ValidateOutputDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("No output location was selected.");
        }
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, ".clipstudio_write_test_" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, [1]);
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new IOException("The output location is not writable: " + ex.Message, ex);
        }
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Folder could not be deleted: " + path, ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { await StopAsync().ConfigureAwait(false); }
        catch (Exception ex) { Log.Warn("Error while disposing AudioEngine", ex); }
        _lifecycleGate.Dispose();
        _finalizeGate.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private sealed class CaptureStream : IDisposable
    {
        private readonly AudioEngine _engine;
        private readonly WasapiRecorder _recorder;
        private readonly List<IDisposable> _resources;
        private bool _started;
        private bool _intentionalStop;
        private bool _disposed;

        public TrackKind Track { get; }
        public SourceTimeline Timeline { get; }

        public CaptureStream(AudioEngine engine, TrackKind track, WasapiRecorder recorder, IEnumerable<IDisposable>? resources = null)
        {
            _engine = engine;
            Track = track;
            _recorder = recorder;
            _resources = resources != null ? resources.ToList() : [];
            Timeline = new SourceTimeline(track);
            _recorder.DataAvailable += OnDataAvailable;
            _recorder.RecordingStopped += OnRecordingStopped;
        }

        private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
        {
            var floats = MemoryMarshal.Cast<byte, float>(buffer);
            if (floats.Length < 2) return;
            _engine.OnStreamPcm(this, floats, flags, qpcPosition);
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (!_intentionalStop && e.Exception != null)
            {
                _engine.OnStreamError(this, e.Exception);
            }
        }

        public void Start()
        {
            _recorder.StartRecording();
            _started = true;
        }

        public void StopAndDispose()
        {
            _intentionalStop = true;
            if (_started)
            {
                try { _recorder.StopRecording(); }
                catch (Exception ex) { Log.Warn("StopRecording error: " + Track, ex); }
                _started = false;
            }
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _intentionalStop = true;
            try
            {
                _recorder.DataAvailable -= OnDataAvailable;
                _recorder.RecordingStopped -= OnRecordingStopped;
            }
            catch { /* egal */ }
            try { _recorder.Dispose(); } catch (Exception ex) { Log.Warn("Recorder dispose error: " + Track, ex); }
            foreach (var r in _resources)
            {
                try { r.Dispose(); } catch { /* egal */ }
            }
        }
    }
}
