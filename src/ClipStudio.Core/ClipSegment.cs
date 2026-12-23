using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>
/// Ein Clip, der gerade aufgenommen wird oder auf seine Finalisierung wartet.
/// Rohdaten liegen als 48-kHz-Float32-Stereo (8 Byte pro Frame) in temporären Dateien.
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

    /// <summary>Ende in absoluten Timeline-Frames; null solange der Clip noch der aktuelle Clip ist.</summary>
    public long? EndFrame { get; set; }

    /// <summary>Darf noch (verspätet) hineingeschrieben werden?</summary>
    public bool Accepting { get; set; } = true;

    /// <summary>Anzahl laufender Speicheraufträge, die diesen Chunk noch lesen (schützt vor Löschung).</summary>
    public int PinCount { get; set; }

    public long[] MaxWrittenEndFrame { get; } = [long.MinValue, long.MinValue, long.MinValue];

    private readonly FileStream?[] _streams = new FileStream?[3];
    private readonly long[] _writePos = [-1, -1, -1];

    public ClipSegment(int index, long startFrame, DateTime sessionStartLocal, string sessionWorkDir)
    {
        Index = index;
        StartFrame = startFrame;
        ClipStartLocal = sessionStartLocal.AddSeconds(startFrame / (double)AudioConst.SampleRate);
        ClipStartOffset = new DateTimeOffset(ClipStartLocal);
        TempDir = Path.Combine(sessionWorkDir, $"seg_{index:D4}");
        RawPaths =
        [
            Path.Combine(TempDir, "mic.raw"),
            Path.Combine(TempDir, "discord.raw"),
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
        EnsureStream(t);

        long offsetFrames = frame - StartFrame;
        long byteOffset = offsetFrames * AudioConst.BytesPerFrame;
        var stream = _streams[t]!;
        if (_writePos[t] != byteOffset)
        {
            stream.Seek(byteOffset, SeekOrigin.Begin);
            _writePos[t] = byteOffset;
        }

        stream.Write(MemoryMarshal.AsBytes(frames.Slice(0, count * 2)));
        _writePos[t] += (long)count * AudioConst.BytesPerFrame;

        long absEnd = frame + count;
        if (absEnd > MaxWrittenEndFrame[t]) MaxWrittenEndFrame[t] = absEnd;
    }

    private void EnsureStream(int track)
    {
        if (_streams[track] != null) return;
        Directory.CreateDirectory(TempDir);
        _streams[track] = new FileStream(
            RawPaths[track],
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.Read,
            StreamBufferBytes,
            FileOptions.None);
        _writePos[track] = 0;
    }

    /// <summary>Spült die Schreibpuffer, ohne die Handles zu schließen (für den Rollpuffer-Snapshot).</summary>
    public void FlushStreams()
    {
        for (int i = 0; i < _streams.Length; i++)
        {
            var s = _streams[i];
            if (s == null) continue;
            try { s.Flush(); }
            catch (Exception ex) { Log.Warn("Chunk-Puffer konnte nicht gespült werden: " + RawPaths[i], ex); }
        }
    }

    /// <summary>Schließt die Rohdatei-Handles (muss nach dem Entfernen aus dem Routing erfolgen).</summary>
    public void CloseStreams()
    {
        for (int i = 0; i < _streams.Length; i++)
        {
            var s = _streams[i];
            if (s == null) continue;
            try
            {
                s.Flush();
                s.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("Rohdatei konnte nicht sauber geschlossen werden: " + RawPaths[i], ex);
            }
            _streams[i] = null;
        }
    }

    public void Discard()
    {
        CloseStreams();
        try
        {
            if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Temporärer Clip-Ordner konnte nicht gelöscht werden: " + TempDir, ex);
        }
    }
}
