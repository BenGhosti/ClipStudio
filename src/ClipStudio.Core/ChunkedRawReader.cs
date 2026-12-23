using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>
/// Liest einen Zeitausschnitt (ClipSaveJob) sequenziell aus den Rollpuffer-Chunks einer Spur.
/// Fehlende Chunks oder noch nicht geschriebene Bereiche werden als Stille (Nullen) geliefert.
/// Die Chunk-Dateien werden mit FileShare.ReadWrite geöffnet, damit die Aufnahme weiterlaufen kann.
/// </summary>
internal sealed class ChunkedRawReader : IDisposable
{
    private readonly IReadOnlyList<ChunkSlice> _slices;
    private readonly int _track;
    private int _sliceIndex = -1;
    private FileStream? _stream;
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
            if (_stream != null)
            {
                var bytes = MemoryMarshal.AsBytes(dest.Slice(framesRead * AudioConst.Channels, want * AudioConst.Channels));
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
                    // Datei endet vorzeitig -> Rest dieses Slice bleibt Stille.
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

        while (++_sliceIndex < _slices.Count)
        {
            var slice = _slices[_sliceIndex];
            _remainingInSlice = slice.Frames;
            if (slice.Chunk != null)
            {
                string path = slice.Chunk.RawPaths[_track];
                try
                {
                    if (File.Exists(path))
                    {
                        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024, FileOptions.SequentialScan);
                        long skipFrames = slice.StartFrame - slice.Chunk.StartFrame;
                        if (skipFrames > 0) fs.Seek(skipFrames * AudioConst.BytesPerFrame, SeekOrigin.Begin);
                        _stream = fs;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Chunk-Datei konnte nicht gelesen werden: " + path, ex);
                    _stream = null;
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
    }
}
