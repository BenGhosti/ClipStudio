using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>
/// Rollpuffer-Chunk (10 Sekunden) für die drei Audiospuren.
/// Im Replay-Modus liegt er komplett im RAM (MemoryBacked) – keine SSD-Dauerschreiblast.
/// In der Daueraufnahme wird er als Rohdatei im Arbeitsordner gespeichert.
/// Alle Schreibzugriffe erfolgen unter der Sperre der AudioEngine.
/// </summary>
internal sealed class ClipSegment
{
    private const int StreamBufferBytes = 128 * 1024;

    public int Index { get; }
    public long StartFrame { get; }
    public DateTime ClipStartLocal { get; }
    public DateTimeOffset ClipStartOffset { get; }
    public string TempDir { get; }
    public string[] RawPaths { get; }
    public bool MemoryBacked { get; }

    public long? EndFrame { get; set; }
    public bool Accepting { get; set; } = true;
    public int PinCount { get; set; }

    private const int TrackCount = AudioConst.SourceTrackCount;
    public long[] MaxWrittenEndFrame { get; } = Enumerable.Repeat(long.MinValue, TrackCount).ToArray();

    private readonly FileStream?[] _streams = new FileStream?[TrackCount];
    private readonly long[] _writePos = Enumerable.Repeat(-1L, TrackCount).ToArray();
    private readonly byte[]?[] _memory = new byte[]?[TrackCount];
    private readonly int _memoryCapacityBytes;

    public ClipSegment(int index, long startFrame, DateTime sessionStartLocal, string sessionWorkDir, bool memoryBacked = false, long memoryCapacityFrames = 0)
    {
        Index = index;
        StartFrame = startFrame;
        MemoryBacked = memoryBacked;
        _memoryCapacityBytes = memoryCapacityFrames > 0 ? checked((int)(memoryCapacityFrames * AudioConst.BytesPerFrame)) : 0;
        ClipStartLocal = sessionStartLocal.AddSeconds(startFrame / (double)AudioConst.SampleRate);
        ClipStartOffset = new DateTimeOffset(ClipStartLocal);
        TempDir = Path.Combine(sessionWorkDir, $"seg_{index:D4}");
        RawPaths =
        [
            Path.Combine(TempDir, "mic.raw"),
            Path.Combine(TempDir, "discord.raw"),
            Path.Combine(TempDir, "spotify.raw"),
            Path.Combine(TempDir, "pc.raw")
        ];
    }

    /// <summary>Schreibt Float32-Stereo-Frames an die Position absStartFrame der Aufnahme-Timeline.</summary>
    public void Write(TrackKind track, long absStartFrame, ReadOnlySpan<float> frames)
    {
        if (!Accepting) return;
        int count = frames.Length / 2;
        if (count <= 0) return;

        long frame = absStartFrame;
        if (frame < StartFrame)
        {
            int skip = (int)Math.Min(count, StartFrame - frame);
            frames = frames.Slice(skip * 2);
            frame += skip;
            count -= skip;
            if (count <= 0) return;
        }
        if (EndFrame.HasValue)
        {
            if (frame >= EndFrame.Value) return;
            long allowed = EndFrame.Value - frame;
            if (count > allowed)
            {
                count = (int)allowed;
                frames = frames.Slice(0, count * 2);
                if (count <= 0) return;
            }
        }

        int t = (int)track;
        long offsetFrames = frame - StartFrame;
        long byteOffset = offsetFrames * AudioConst.BytesPerFrame;
        var bytes = MemoryMarshal.AsBytes(frames.Slice(0, count * 2));

        if (MemoryBacked)
        {
            int needed = checked((int)(byteOffset + bytes.Length));
            var mem = _memory[t];
            if (mem == null)
            {
                int cap = _memoryCapacityBytes > 0 ? _memoryCapacityBytes : NextPow2(Math.Max(256 * 1024, needed));
                mem = new byte[cap];
                _memory[t] = mem;
            }
            else if (needed > mem.Length)
            {
                int cap = Math.Max(needed, NextPow2(needed));
                Array.Resize(ref _memory[t], cap);
                mem = _memory[t]!;
            }
            bytes.CopyTo(mem.AsSpan(checked((int)byteOffset)));
            _writePos[t] = byteOffset + bytes.Length;
        }
        else
        {
            EnsureStream(t);
            var stream = _streams[t]!;
            if (_writePos[t] != byteOffset)
            {
                stream.Seek(byteOffset, SeekOrigin.Begin);
                _writePos[t] = byteOffset;
            }
            stream.Write(bytes);
            _writePos[t] += bytes.Length;
        }

        long absEnd = frame + count;
        if (absEnd > MaxWrittenEndFrame[t]) MaxWrittenEndFrame[t] = absEnd;
    }

    private static int NextPow2(int v)
    {
        int p = 1;
        while (p < v && p < 64 * 1024 * 1024) p <<= 1;
        return p;
    }

    private void EnsureStream(int track)
    {
        if (_streams[track] != null) return;
        Directory.CreateDirectory(TempDir);
        _streams[track] = new FileStream(RawPaths[track], FileMode.Create, FileAccess.ReadWrite, FileShare.Read, StreamBufferBytes, FileOptions.None);
        _writePos[track] = 0;
    }

    /// <summary>Nur RAM-Chunks: Puffer + gültige Länge in Bytes (für ChunkedRawReader).</summary>
    internal byte[]? GetMemoryBuffer(int track) => _memory[track];

    internal long GetMemoryValidBytes(int track)
    {
        if (MaxWrittenEndFrame[track] == long.MinValue) return 0;
        long frames = Math.Max(0, MaxWrittenEndFrame[track] - StartFrame);
        var buf = _memory[track];
        if (buf == null) return 0;
        return Math.Min(buf.Length, frames * AudioConst.BytesPerFrame);
    }

    internal long GetMemoryAllocatedBytes()
    {
        long sum = 0;
        for (int i = 0; i < TrackCount; i++) sum += _memory[i]?.Length ?? 0;
        return sum;
    }

    public void FlushStreams()
    {
        for (int i = 0; i < _streams.Length; i++)
        {
            var s = _streams[i];
            if (s == null) continue;
            try { s.Flush(); }
            catch (Exception ex) { Log.Warn("Chunk buffer could not be flushed: " + RawPaths[i], ex); }
        }
    }

    public void CloseStreams()
    {
        for (int i = 0; i < _streams.Length; i++)
        {
            var s = _streams[i];
            if (s == null) continue;
            try { s.Flush(); s.Dispose(); }
            catch (Exception ex) { Log.Warn("Raw file could not be closed cleanly: " + RawPaths[i], ex); }
            _streams[i] = null;
        }
    }

    public void Discard()
    {
        CloseStreams();
        for (int i = 0; i < TrackCount; i++) _memory[i] = null;
        try
        {
            if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Temporary clip folder could not be deleted: " + TempDir, ex);
        }
    }
}
