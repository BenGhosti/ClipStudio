using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>
/// Liest einen Zeitausschnitt (ClipSaveJob) sequenziell aus den Rollpuffer-Chunks einer Spur.
/// Unterstützt RAM-Chunks (Replay) und Rohdatei-Chunks (Daueraufnahme). Fehlende Bereiche = Stille.
/// </summary>
internal sealed class ChunkedRawReader : IDisposable
{
    private readonly IReadOnlyList<ChunkSlice> _slices;
    private readonly int _track;
    private int _sliceIndex = -1;
    private FileStream? _stream;
    private byte[]? _memory;
    private long _memoryPos;
    private long _memoryValid;
    private long _remainingInSlice;
    private long _framesRemaining;

    public ChunkedRawReader(ClipSaveJob job, int track)
    {
        _slices = job.Slices;
        _track = track;
        _framesRemaining = job.TotalFrames;
    }

    public void ReadFrames(Span<float> destination, int frames)
    {
        int floatsWanted = frames * AudioConst.Channels;
        if (destination.Length < floatsWanted) throw new ArgumentException("Zielpuffer zu klein.");
        var dest = destination.Slice(0, floatsWanted);
        dest.Clear();

        int framesToRead = (int)Math.Min(frames, _framesRemaining);
        if (framesToRead <= 0) return;

        int framesRead = 0;
        while (framesRead < framesToRead)
        {
            while (_remainingInSlice <= 0)
            {
                if (!OpenNextSlice())
                {
                    _framesRemaining -= framesToRead - framesRead;
                    return;
                }
            }

            int want = (int)Math.Min(framesToRead - framesRead, _remainingInSlice);
            int wantBytes = want * AudioConst.BytesPerFrame;
            var destFloatSlice = dest.Slice(framesRead * AudioConst.Channels, want * AudioConst.Channels);

            if (_memory != null)
            {
                long avail = Math.Max(0, Math.Min(wantBytes, _memoryValid - _memoryPos));
                if (avail > 0)
                {
                    _memory.AsSpan(checked((int)_memoryPos), (int)avail).CopyTo(MemoryMarshal.AsBytes(destFloatSlice));
                }
                _memoryPos += wantBytes;
            }
            else if (_stream != null)
            {
                var bytes = MemoryMarshal.AsBytes(destFloatSlice);
                int got = 0;
                while (got < bytes.Length)
                {
                    int n;
                    try { n = _stream.Read(bytes.Slice(got)); }
                    catch { n = 0; }
                    if (n <= 0) break;
                    got += n;
                }
                if (got < bytes.Length)
                {
                    _stream.Dispose();
                    _stream = null;
                }
            }

            framesRead += want;
            _remainingInSlice -= want;
            _framesRemaining -= want;
        }
    }

    private bool OpenNextSlice()
    {
        if (_stream != null)
        {
            _stream.Dispose();
            _stream = null;
        }
        _memory = null;

        while (++_sliceIndex < _slices.Count)
        {
            var slice = _slices[_sliceIndex];
            _remainingInSlice = slice.Frames;
            if (slice.Chunk != null)
            {
                long skipBytes = (slice.StartFrame - slice.Chunk.StartFrame) * AudioConst.BytesPerFrame;
                if (slice.Chunk.MemoryBacked)
                {
                    _memory = slice.Chunk.GetMemoryBuffer(_track);
                    _memoryValid = slice.Chunk.GetMemoryValidBytes(_track);
                    _memoryPos = skipBytes;
                }
                else
                {
                    string path = slice.Chunk.RawPaths[_track];
                    try
                    {
                        if (File.Exists(path))
                        {
                            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024, FileOptions.SequentialScan);
                            if (skipBytes > 0) fs.Seek(skipBytes, SeekOrigin.Begin);
                            _stream = fs;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Chunk-Datei konnte nicht gelesen werden: " + path, ex);
                        _stream = null;
                    }
                }
            }
            return true;
        }

        _remainingInSlice = 0;
        return false;
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
        _memory = null;
    }
}
