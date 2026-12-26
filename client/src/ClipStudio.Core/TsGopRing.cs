using System.Diagnostics;

namespace ClipStudio.Core;

/// <summary>
/// Geparster Video-Clip aus dem MPEG-TS-Ring: Verweis auf unveränderliche GOP-Puffer + PAT/PMT,
/// die der Finalizer in eine temporäre .ts-Datei schreibt und per Stream-Copy in die Master-MKV muxt.
/// </summary>
public sealed class VideoClipSnapshot
{
    public int MonitorIndex { get; init; }
    public string MonitorLabel { get; init; } = string.Empty;
    public long StartFrame { get; init; }
    public long EndFrame { get; init; }
    public byte[] PatPmt { get; init; } = [];
    public List<byte[]> GopData { get; init; } = [];
    /// <summary>Nur Daueraufnahme: fertige temporäre TS-Datei (wird vom Finalizer gelesen und danach gelöscht).</summary>
    public string? TempTsFilePath { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Fps { get; init; }
    public string CodecTag { get; init; } = string.Empty; // z.B. h264, hevc, av1 (Tag-Wert)
    public string EncoderName { get; init; } = string.Empty;
    public double TargetBitrateMbps { get; init; }
    public long TotalBytes { get; init; }

    public long DurationFrames => EndFrame - StartFrame;
}

/// <summary>
/// Liest den MPEG-TS-Bytestrom eines FFmpeg-Encoders, erkennt Keyframes über den
/// random_access_indicator und hält die letzten GOPs im RAM (Replay) bzw. schreibt sie
/// fortlaufend in eine temporäre TS-Datei (Daueraufnahme).
/// </summary>
internal sealed class TsGopRing
{
    private const int PacketSize = 188;
    private const double TicksPerSecond = 10_000_000.0; // QPC/Stopwatch auf Windows

    private sealed class Gop
    {
        public long StartPts;
        public byte[] Data = [];
    }

    private readonly object _lock = new();
    private readonly long _engineT0Qpc;
    private readonly long _clipLengthFrames;
    private readonly long _ramBudgetBytes;
    private readonly bool _continuous;
    private readonly FileStream? _sink;
    private readonly string? _sinkPath;
    private readonly long _latencyFrames;
    private readonly Func<long>? _firstFrameQpc;
    /// <summary>Extra delay of the showinfo log line after real capture (hwdownload + format filter), 20 ms.</summary>
    private readonly long _showInfoLatencyFrames = (long)(0.02 * AudioConst.SampleRate);

    private readonly byte[] _packet = new byte[PacketSize];
    private int _packetFill;
    private bool _synced;
    private bool _sinkPatPmtWritten;
    private bool _snapshotTaken;

    private byte[]? _patPacket;
    private byte[]? _pmtPacket;
    private int _pmtPid = -1;
    private int _videoPid = -1;

    private readonly MemoryStream _current = new(128 * 1024);
    private readonly List<Gop> _gops = [];
    private long _totalGopBytes;

    private bool _open;
    private bool _anchored;
    private long _firstPts;
    private long _currentGopStartPts;
    private long _lastPesPts = -1;
    private long _anchorFrame;

    public bool IsReady { get { lock (_lock) return _open && _anchored && _lastPesPts >= _firstPts; } }
    public long AnchorFrame { get { lock (_lock) return _anchorFrame; } }

    public TsGopRing(long engineT0Qpc, long clipLengthFrames, long ramBudgetBytes, bool continuous, string? sinkPath, Func<long>? firstFrameQpc = null)
    {
        _engineT0Qpc = engineT0Qpc;
        _firstFrameQpc = firstFrameQpc;
        _clipLengthFrames = clipLengthFrames;
        _ramBudgetBytes = Math.Max(64L * 1024 * 1024, ramBudgetBytes);
        _continuous = continuous;
        _sinkPath = sinkPath;
        _latencyFrames = (long)(0.06 * AudioConst.SampleRate); // konservativer Capture-/Encoder-Versatz
        if (continuous && !string.IsNullOrWhiteSpace(sinkPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(sinkPath)!);
            _sink = new FileStream(sinkPath, FileMode.Create, FileAccess.Write, FileShare.Read, 256 * 1024);
        }
    }

    public void Feed(ReadOnlySpan<byte> data, long arrivalQpc)
    {
        lock (_lock)
        {
            if (_snapshotTaken && _continuous) return;
            int i = 0;
            while (i < data.Length)
            {
                if (!_synced)
                {
                    if (data[i] != 0x47) { i++; _packetFill = 0; continue; }
                    _synced = true;
                    _packetFill = 0;
                }
                int copy = Math.Min(PacketSize - _packetFill, data.Length - i);
                data.Slice(i, copy).CopyTo(_packet.AsSpan(_packetFill, copy));
                _packetFill += copy;
                i += copy;
                if (_packetFill == PacketSize)
                {
                    _packetFill = 0;
                    if (_packet[0] != 0x47)
                    {
                        _synced = false;
                        continue;
                    }
                    ProcessPacket(_packet, arrivalQpc);
                }
            }
        }
    }

    private void ProcessPacket(byte[] p, long arrivalQpc)
    {
        int pid = ((p[1] & 0x1F) << 8) | p[2];

        if (pid == 0)
        {
            _patPacket = (byte[])p.Clone();
            ParsePat(p);
            return;
        }
        if (pid == 0x11 || pid == 0x1FFF) return;
        if (pid == _pmtPid || (pid == 0x1000 && _patPacket == null) || (pid == 0x1000))
        {
            // PMT (FFmpeg nutzt 0x1000; bei anderer PID würde sie über _pmtPid erkannt)
            if (pid == _pmtPid || _pmtPacket == null)
            {
                _pmtPacket = (byte[])p.Clone();
                if (_pmtPid < 0) _pmtPid = pid;
                return;
            }
        }
        if (_videoPid >= 0 && pid != _videoPid) return;

        bool pusi = ((p[1] >> 6) & 1) != 0;
        int afc = (p[3] >> 4) & 3;

        if (pusi)
        {
            int idx = 4;
            int rai = 0;
            if (afc == 2 || afc == 3)
            {
                int afl = p[4];
                if (afl > 0) rai = (p[5] >> 6) & 1;
                idx = 5 + afl;
            }
            if ((afc == 1 || afc == 3) && idx + 14 <= PacketSize && p[idx] == 0 && p[idx + 1] == 0 && p[idx + 2] == 1)
            {
                int flags = p[idx + 7];
                long pts = -1;
                if ((flags & 0x80) != 0)
                {
                    pts = ((long)(p[idx + 9] >> 1 & 7) << 30)
                          | ((long)p[idx + 10] << 22)
                          | ((long)(p[idx + 11] >> 1) << 15)
                          | ((long)p[idx + 12] << 7)
                          | ((long)(p[idx + 13] >> 1));
                }
                if (_videoPid < 0) _videoPid = pid;
                if (pid != _videoPid) return;

                if (pts >= 0)
                {
                    _lastPesPts = pts;
                    if (rai != 0)
                    {
                        StartNewGop(pts, p, arrivalQpc);
                    }
                    else
                    {
                        AppendPacket(p);
                    }
                }
                else
                {
                    AppendPacket(p);
                }
                return;
            }
            if (_videoPid == pid) AppendPacket(p);
            return;
        }

        if (_videoPid == pid) AppendPacket(p);
    }

    private void ParsePat(byte[] p)
    {
        int afc = (p[3] >> 4) & 3;
        int idx = 4;
        if (afc == 2 || afc == 3) idx = 5 + p[4];
        if (afc == 0 || afc == 2 || idx >= PacketSize) return;
        int pointer = p[idx];
        int pos = idx + 1 + pointer;
        if (pos + 8 > PacketSize || p[pos] != 0x00) return;
        int sectionLength = ((p[pos + 1] & 0x0F) << 8) | p[pos + 2];
        int end = Math.Min(PacketSize, pos + 3 + sectionLength - 4);
        int p0 = pos + 8;
        while (p0 + 4 <= end)
        {
            int program = (p[p0] << 8) | p[p0 + 1];
            int pid = ((p[p0 + 2] & 0x1F) << 8) | p[p0 + 3];
            if (program != 0)
            {
                _pmtPid = pid;
                return;
            }
            p0 += 4;
        }
    }

    private void AppendPacket(byte[] p)
    {
        if (!_open) return; // Pakete vor dem ersten Keyframe ignorieren
        _current.Write(p, 0, PacketSize);
    }

    private void StartNewGop(long pts, byte[] firstPacket, long arrivalQpc)
    {
        if (_open)
        {
            FinalizeCurrentGop(pts);
        }
        _current.SetLength(0);
        _open = true;
        _currentGopStartPts = pts;

        if (!_anchored)
        {
            _anchored = true;
            _firstPts = pts;
            // The first frame is captured by ddagrab much earlier than the first encoded keyframe packet arrives
            // (encoder queue / startup latency: ~0.2 s AMF, up to ~0.5 s software x264). Using the packet arrival would
            // shift the video that much later than the audio. Instead anchor on the arrival of FFmpeg's showinfo log
            // line for frame 0, which is emitted right when the captured frame passes the filter (before the encoder).
            long showInfoQpc = _firstFrameQpc?.Invoke() ?? 0;
            long referenceQpc = showInfoQpc > 0 ? showInfoQpc : arrivalQpc;
            long latency = showInfoQpc > 0 ? _showInfoLatencyFrames : _latencyFrames;
            long referenceFrames = (long)Math.Round((referenceQpc - _engineT0Qpc) * (double)AudioConst.SampleRate / Stopwatch.Frequency);
            _anchorFrame = Math.Max(0, referenceFrames - latency);
            Log.Info($"Video anchor: frame={_anchorFrame} ({_anchorFrame / (double)AudioConst.SampleRate:0.000}s) via {(showInfoQpc > 0 ? "showinfo" : "packet-arrival")}, packet delay={(arrivalQpc - referenceQpc) * 1000.0 / Stopwatch.Frequency:0} ms");
        }
        _current.Write(firstPacket, 0, PacketSize);
    }

    private void FinalizeCurrentGop(long endPts)
    {
        if (_current.Length == 0) return;
        byte[] data = _current.ToArray();
        if (_continuous)
        {
            WritePatPmtToSink();
            _sink?.Write(data, 0, data.Length);
            _sink?.Flush();
        }
        else
        {
            _gops.Add(new Gop { StartPts = _currentGopStartPts, Data = data });
            _totalGopBytes += data.Length;
            EvictOldGops();
        }
    }

    private void EvictOldGops()
    {
        long nowPts = _lastPesPts >= 0 ? _lastPesPts : _currentGopStartPts;
        long retentionPts = (long)((_clipLengthFrames + 12L * AudioConst.SampleRate) * 90000.0 / AudioConst.SampleRate);
        while (_gops.Count > 1)
        {
            bool tooOld = nowPts - _gops[0].StartPts > retentionPts;
            bool tooBig = _totalGopBytes > _ramBudgetBytes;
            if (!tooOld && !tooBig) break;
            _totalGopBytes -= _gops[0].Data.Length;
            _gops.RemoveAt(0);
        }
    }

    private byte[] BuildPatPmt()
    {
        var list = new List<byte>(PacketSize * 2);
        if (_patPacket != null) list.AddRange(_patPacket);
        if (_pmtPacket != null) list.AddRange(_pmtPacket);
        return list.ToArray();
    }

    private void WritePatPmtToSink()
    {
        if (_sink == null || _sinkPatPmtWritten) return;
        _sinkPatPmtWritten = true;
        if (_patPacket != null) _sink.Write(_patPacket, 0, _patPacket.Length);
        if (_pmtPacket != null) _sink.Write(_pmtPacket, 0, _pmtPacket.Length);
    }

    private long MapFrameLocked(long pts)
    {
        return _anchorFrame + (long)Math.Round((pts - _firstPts) * (double)AudioConst.SampleRate / 90000.0);
    }

    /// <summary>
    /// Erstellt einen Clip-Snapshot für die letzten clipLengthFrames bis pressFrame.
    /// Der Start wird auf den letzten Keyframe davor gelegt (Clip ggf. bis GOP-Länge länger).
    /// </summary>
    public VideoClipSnapshot? CreateSnapshot(long pressFrame, int monitorIndex, string monitorLabel, int width, int height, int fps,
        string codecTag, string encoderName, double targetBitrateMbps)
    {
        lock (_lock)
        {
            if (!_open || !_anchored || _lastPesPts < _firstPts) return null;

            long latestPts = _lastPesPts;
            long endFrame = Math.Min(pressFrame, MapFrameLocked(latestPts));
            if (endFrame <= _anchorFrame) return null;

            if (_continuous)
            {
                if (_snapshotTaken) return null;
                _snapshotTaken = true;
                FinalizeCurrentGop(latestPts);
                WritePatPmtToSink();
                try { _sink?.Flush(); _sink?.Dispose(); } catch { /* egal */ }
                long len = _sinkPath != null && File.Exists(_sinkPath) ? new FileInfo(_sinkPath).Length : 0;
                return new VideoClipSnapshot
                {
                    MonitorIndex = monitorIndex,
                    MonitorLabel = monitorLabel,
                    StartFrame = _anchorFrame,
                    EndFrame = endFrame,
                    TempTsFilePath = _sinkPath,
                    Width = width,
                    Height = height,
                    Fps = fps,
                    CodecTag = codecTag,
                    EncoderName = encoderName,
                    TargetBitrateMbps = targetBitrateMbps,
                    TotalBytes = len
                };
            }

            long targetStartFrame = endFrame - _clipLengthFrames;
            long targetStartPts = (long)Math.Round(_firstPts + (targetStartFrame - _anchorFrame) * 90000.0 / AudioConst.SampleRate);

            // Kandidaten: alle abgeschlossenen GOPs + der aktuell offene GOP (dessen Start ist immer der späteste).
            int chosen;
            long chosenStartPts;
            if (_currentGopStartPts <= targetStartPts)
            {
                chosen = _gops.Count; // aktueller GOP ist Start
                chosenStartPts = _currentGopStartPts;
            }
            else
            {
                chosen = 0;
                chosenStartPts = _gops.Count > 0 ? _gops[0].StartPts : _currentGopStartPts;
                for (int i = 0; i < _gops.Count; i++)
                {
                    if (_gops[i].StartPts <= targetStartPts) { chosen = i; chosenStartPts = _gops[i].StartPts; }
                    else break;
                }
            }

            var gops = new List<byte[]>();
            if (chosen < _gops.Count)
            {
                for (int i = chosen; i < _gops.Count; i++) gops.Add(_gops[i].Data);
                if (_current.Length > 0) gops.Add(_current.ToArray());
            }
            else if (_current.Length > 0)
            {
                gops.Add(_current.ToArray());
            }
            if (gops.Count == 0) return null;
            long startFrame = MapFrameLocked(chosenStartPts);
            long totalBytes = 0;
            foreach (var g in gops) totalBytes += g.Length;

            return new VideoClipSnapshot
            {
                MonitorIndex = monitorIndex,
                MonitorLabel = monitorLabel,
                StartFrame = startFrame,
                EndFrame = endFrame,
                PatPmt = BuildPatPmt(),
                GopData = gops,
                Width = width,
                Height = height,
                Fps = fps,
                CodecTag = codecTag,
                EncoderName = encoderName,
                TargetBitrateMbps = targetBitrateMbps,
                TotalBytes = totalBytes
            };
        }
    }

    /// <summary>Nur Info/Diagnose: aktuell im RAM gehaltene GOPs und Bytes.</summary>
    public (int Gops, long Bytes, long BufferedFrames) GetStats()
    {
        lock (_lock)
        {
            if (!_anchored || _lastPesPts < _firstPts) return (0, 0, 0);
            long startPts = _gops.Count > 0 ? _gops[0].StartPts : _firstPts;
            long frames = (long)Math.Round((_lastPesPts - startPts) * (double)AudioConst.SampleRate / 90000.0);
            return (_gops.Count, _totalGopBytes + _current.Length, frames);
        }
    }
}
