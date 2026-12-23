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

    private int _chunkCounter;
    private int _saveCounter;
    private readonly Dictionary<long, ClipSegment> _chunkByIndex = new();
    private readonly List<ClipSegment> _chunks = new();
    private readonly List<Task> _finalizeTasks = new();
    private int _pendingFinalizations;
    private int _completedClips;

    private CaptureStream? _micStream;
    private CaptureStream? _discordStream;
    private CaptureStream? _pcStream;
    private int? _discordPid;

    private readonly float[] _gains = [1f, 1f, 1f];
    private readonly float[] _meterPeak = new float[3];
    private readonly float[] _wavePeak = new float[3];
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
                    Log.Warn("Mikrofon konnte nicht gelesen werden", ex);
                }
                finally
                {
                    try { device.Dispose(); } catch { /* egal */ }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Mikrofone konnten nicht aufgezählt werden", ex);
        }
        return result;
    }

    public async Task StartAsync(CaptureOptions capture, OutputOptions output, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_running) throw new InvalidOperationException("Es läuft bereits eine Aufnahme.");
            }

            ValidateOutputDirectory(output.OutputDirectory);
            AppPaths.EnsureDirectories();

            var cap = CloneCapture(capture);
            var outOpt = new OutputOptions
            {
                OutputDirectory = Path.GetFullPath(output.OutputDirectory),
                CreateMultitrackMkv = output.CreateMultitrackMkv,
                SaveStemWavs = output.SaveStemWavs,
                FfmpegPath = output.FfmpegPath
            };

            string sessionWork = Path.Combine(AppPaths.WorkRoot, "session_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionWork);

            var warnings = new List<string>();
            var built = new List<CaptureStream>();

            CaptureStream? mic = null, discord = null, pc = null;
            var discordInfo = ProcessDetector.FindDiscord(cap.ProcessNameOverride);

            if (cap.MicEnabled)
            {
                try
                {
                    mic = BuildMicStream(cap.MicDeviceId);
                    built.Add(mic);
                }
                catch (Exception ex)
                {
                    warnings.Add("Mikrofon konnte nicht gestartet werden: " + ex.Message);
                    Log.Error("Mikrofon-Stream konnte nicht erstellt werden", ex);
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
                    warnings.Add("Discord-Audio konnte nicht erfasst werden: " + ex.Message);
                    Log.Error("Discord-Stream konnte nicht erstellt werden", ex);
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
                    Log.Warn("PC-Prozess-Loopback fehlgeschlagen, Fallback auf Geräte-Loopback", ex);
                    try
                    {
                        pc = BuildRenderLoopbackStream();
                        built.Add(pc);
                        warnings.Add("PC-Audio wird als Gesamt-Loopback erfasst; die Trennung von Discord ist dabei nicht möglich.");
                    }
                    catch (Exception ex2)
                    {
                        warnings.Add("PC-Audio konnte nicht gestartet werden: " + ex2.Message);
                        Log.Error("PC-Loopback-Fallback fehlgeschlagen", ex2);
                    }
                }
            }

            if (built.Count == 0)
            {
                TryDeleteDir(sessionWork);
                string msg = "Keine Audioquelle konnte gestartet werden.";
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
                _discordPid = discordInfo?.Pid;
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
                        warnings.Add($"{AudioConst.TrackDisplayNames[(int)stream.Track]} konnte nicht gestartet werden: {ex.Message}");
                        Log.Error("Stream-Start fehlgeschlagen: " + stream.Track, ex);
                        stream.Dispose();
                    }
                }

                if (started.Count == 0)
                {
                    string msg = "Keine Audioquelle konnte gestartet werden.";
                    if (warnings.Count > 0) msg += " " + string.Join(" ", warnings);
                    throw new InvalidOperationException(msg);
                }

                _micStream = started.FirstOrDefault(s => s.Track == TrackKind.Mic);
                _discordStream = started.FirstOrDefault(s => s.Track == TrackKind.Discord);
                _pcStream = started.FirstOrDefault(s => s.Track == TrackKind.Pc);
            }
            catch
            {
                foreach (var stream in started) stream.StopAndDispose();
                foreach (var stream in built) if (!started.Contains(stream)) stream.Dispose();
                ResetAfterFailedStart(sessionWork);
                throw;
            }

            Log.Info($"Aufnahme gestartet: Mikrofon={(mic != null)}, DiscordPID={(discordInfo != null ? discordInfo.Pid.ToString() : "-")}, PC={(pc != null)}, Cliplänge={cap.ClipLengthFrames / (double)AudioConst.SampleRate:F1}s");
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
            if (!_running) return false;

            long end = CurrentTimelineFrameLocked();
            long start = Math.Max(0, end - _clipLengthFrames);
            if (end - start < AudioConst.MinClipFrames) return false;

            var job = CreateSaveJobLocked(start, end);
            QueueFinalizeLocked(job, SaveDrainDelayMs);
            Log.Info($"Replay-Clip angefordert: {(start / (double)AudioConst.SampleRate):F2}s bis {(end / (double)AudioConst.SampleRate):F2}s ({(end - start) / (double)AudioConst.SampleRate:F2}s)");
            return true;
        }
    }

    public LiveStatus GetLiveStatus()
    {
        lock (_gate)
        {
            if (!_running)
            {
                return new LiveStatus
                {
                    IsRunning = false,
                    CompletedClips = _completedClips,
                    PendingFinalizations = _pendingFinalizations,
                    DiscordPid = _discordPid
                };
            }

            long now = CurrentTimelineFrameLocked();
            CleanupChunksLocked(now);

            long buffered = Math.Min(now, _clipLengthFrames);
            return new LiveStatus
            {
                IsRunning = true,
                RecordedFrames = now,
                // CurrentClipElapsedFrames = aktuell gefüllter Rollpuffer, CurrentClipLengthFrames = Puffergröße.
                CurrentClipElapsedFrames = buffered,
                CurrentClipLengthFrames = _clipLengthFrames,
                NextClipInFrames = Math.Max(0, _clipLengthFrames - buffered),
                ActiveClipNumber = 0,
                CompletedClips = _completedClips,
                PendingFinalizations = _pendingFinalizations,
                DiscordPid = _discordPid
            };
        }
    }

    public MeterSnapshot ConsumeMeters()
    {
        lock (_gate)
        {
            var meter = new float[3];
            var wave = new float[3];
            for (int i = 0; i < 3; i++)
            {
                meter[i] = _meterPeak[i];
                wave[i] = _wavePeak[i];
                _meterPeak[i] = 0f;
                _wavePeak[i] = 0f;
            }
            return new MeterSnapshot(meter, wave);
        }
    }

    public void SetGains(float mic, float discord, float pc)
    {
        lock (_gate)
        {
            _gains[0] = ClampGain(mic);
            _gains[1] = ClampGain(discord);
            _gains[2] = ClampGain(pc);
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
                try { oldD?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Alter Discord-Stream konnte nicht gestoppt werden", ex); }
                try { oldP?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Alter PC-Stream konnte nicht gestoppt werden", ex); }
                Log.Info($"Discord-Ziel aktualisiert: {oldPid?.ToString() ?? "keiner"} -> {info?.Pid.ToString() ?? "keiner"}");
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
                    warnings.Add("Discord-Audio konnte nicht verbunden werden: " + ex.Message);
                    Log.Error("Discord-Stream (Wechsel) fehlgeschlagen", ex);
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
                    Log.Warn("PC-Prozess-Loopback (Wechsel) fehlgeschlagen, Fallback Loopback", ex);
                    try
                    {
                        newPc = BuildRenderLoopbackStream();
                        warnings.Add("PC-Audio wird übergangsweise als Gesamt-Loopback erfasst.");
                    }
                    catch (Exception ex2)
                    {
                        warnings.Add("PC-Audio konnte nicht neu verbunden werden: " + ex2.Message);
                        Log.Error("PC-Fallback (Wechsel) fehlgeschlagen", ex2);
                    }
                }
            }

            var started = new List<CaptureStream>();
            if (newDiscord != null)
            {
                try { newDiscord.Start(); started.Add(newDiscord); }
                catch (Exception ex) { warnings.Add("Discord-Audio konnte nicht gestartet werden: " + ex.Message); newDiscord.Dispose(); newDiscord = null; }
            }
            if (newPc != null)
            {
                try { newPc.Start(); started.Add(newPc); }
                catch (Exception ex) { warnings.Add("PC-Audio konnte nicht gestartet werden: " + ex.Message); newPc.Dispose(); newPc = null; }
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

            try { oldDiscord?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Alter Discord-Stream konnte nicht gestoppt werden", ex); }
            try { oldPc?.StopAndDispose(); } catch (Exception ex) { Log.Warn("Alter PC-Stream konnte nicht gestoppt werden", ex); }

            Log.Info($"Prozessquellen umgestellt: DiscordPID {oldPid?.ToString() ?? "keiner"} -> {info?.Pid.ToString() ?? "keiner"}");
            foreach (var w in warnings) EmitNotice(EngineNoticeLevel.Warning, w);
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
            lock (_gate)
            {
                if (!_running) return;
            }

            var streams = new List<CaptureStream?> { _micStream, _discordStream, _pcStream };
            _micStream = null;
            _discordStream = null;
            _pcStream = null;

            foreach (var stream in streams)
            {
                if (stream == null) continue;
                try { stream.StopAndDispose(); }
                catch (Exception ex) { Log.Warn("Stream konnte nicht sauber gestoppt werden", ex); }
            }

            // Letzte Pakete aus den Capture-Threads verarbeiten lassen.
            await Task.Delay(40).ConfigureAwait(false);

            Task[] pending;
            lock (_gate)
            {
                _running = false;
                pending = _finalizeTasks.Where(t => !t.IsCompleted).ToArray();
                _finalizeTasks.Clear();
            }

            // Noch laufende Speicheraufträge (F9) fertigstellen, bevor der Rollpuffer gelöscht wird.
            if (pending.Length > 0)
            {
                try { await Task.WhenAll(pending).ConfigureAwait(false); }
                catch (Exception ex) { Log.Error("Fehler beim Warten auf die Clip-Finalisierung", ex); }
            }

            lock (_gate)
            {
                DiscardAllChunksLocked();
            }

            string workDir = _sessionWorkDir;
            if (!string.IsNullOrWhiteSpace(workDir))
            {
                TryDeleteDir(workDir);
            }

            Log.Info($"Daueraufnahme beendet, gespeicherte Clips: {_completedClips}");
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
                if (_running) throw new InvalidOperationException("Es läuft bereits eine Aufnahme.");
            }

            ValidateOutputDirectory(output.OutputDirectory);
            AppPaths.EnsureDirectories();

            var cap = CloneCapture(capture);
            var outOpt = new OutputOptions
            {
                OutputDirectory = Path.GetFullPath(output.OutputDirectory),
                CreateMultitrackMkv = output.CreateMultitrackMkv,
                SaveStemWavs = output.SaveStemWavs,
                FfmpegPath = output.FfmpegPath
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
                foreach (var raw in chunk.RawPaths)
                {
                    try
                    {
                        if (File.Exists(raw)) bytes += new FileInfo(raw).Length;
                    }
                    catch { /* egal */ }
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

    private void CleanupChunksLocked(long? nowFrame = null)
    {
        long now = nowFrame ?? CurrentTimelineFrameLocked();
        long cutoff = now - _clipLengthFrames;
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
        var chunk = new ClipSegment(++_chunkCounter, start, _sessionStartLocal, _sessionWorkDir)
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
            lock (_gate)
            {
                gains = [_gains[0], _gains[1], _gains[2]];
                outOpt = _outputOptions;
                ffmpegPath = _outputOptions.FfmpegPath;
            }

            var result = await ClipFinalizer.FinalizeAsync(job, outOpt, gains, ffmpegPath).ConfigureAwait(false);

            lock (_gate)
            {
                _pendingFinalizations = Math.Max(0, _pendingFinalizations - 1);
                _completedClips++;
            }

            Log.Info($"Clip gespeichert: {result.FolderPath} ({result.DurationSeconds:F2}s, {result.SizeBytes / 1024.0 / 1024.0:F1} MB)" + (result.Warning != null ? " | Hinweis: " + result.Warning : string.Empty));
            try { job.DiscardTemp(); } catch { /* egal */ }
            try { ClipFinalized?.Invoke(result); } catch (Exception ex) { Log.Error("Fehler im ClipFinalized-Event", ex); }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _pendingFinalizations = Math.Max(0, _pendingFinalizations - 1);
            }
            Log.Error($"Clip-Finalisierung fehlgeschlagen (Auftrag {job.Index})", ex);
            try { job.DiscardTemp(); } catch { /* egal */ }
            try { ClipFailed?.Invoke($"Clip {job.Index}", ex); } catch (Exception eventEx) { Log.Error("Fehler im ClipFailed-Event", eventEx); }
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
            if (peak > _meterPeak[t]) _meterPeak[t] = peak;
            if (peak > _wavePeak[t]) _wavePeak[t] = peak;
            RoutePacketLocked(stream.Timeline, qpcPosition, samples, frames);
        }
    }

    private void OnStreamError(CaptureStream stream, Exception ex)
    {
        bool running;
        lock (_gate) running = _running;
        if (!running) return;
        Log.Error("Capture-Stream wurde unerwartet beendet: " + stream.Track, ex);
        EmitNotice(EngineNoticeLevel.Error, $"{AudioConst.TrackDisplayNames[(int)stream.Track]}: Aufnahme unterbrochen – {ex.Message}", ex);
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
            PcEnabled = c.PcEnabled,
            ProcessNameOverride = c.ProcessNameOverride,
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
            throw new ArgumentException("Es wurde kein Speicherort ausgewählt.");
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
            throw new IOException("Der Speicherort ist nicht beschreibbar: " + ex.Message, ex);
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
            Log.Warn("Ordner konnte nicht gelöscht werden: " + path, ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { await StopAsync().ConfigureAwait(false); }
        catch (Exception ex) { Log.Warn("Fehler beim Beenden der AudioEngine", ex); }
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
                catch (Exception ex) { Log.Warn("StopRecording-Fehler: " + Track, ex); }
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
            try { _recorder.Dispose(); } catch (Exception ex) { Log.Warn("Recorder-Dispose-Fehler: " + Track, ex); }
            foreach (var r in _resources)
            {
                try { r.Dispose(); } catch { /* egal */ }
            }
        }
    }
}
