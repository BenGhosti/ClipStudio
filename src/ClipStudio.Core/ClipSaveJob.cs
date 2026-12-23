namespace ClipStudio.Core;

/// <summary>Teilstück eines Rollpuffer-Chunks, das für einen zu speichernden Clip gelesen wird.</summary>
internal readonly record struct ChunkSlice(ClipSegment? Chunk, long StartFrame, int Frames);

/// <summary>
/// Ein Speicherauftrag für die letzten N Minuten aus dem Rollpuffer.
/// Die benötigten Chunks sind so lange gepinnt, bis der Clip fertig geschrieben wurde.
/// </summary>
internal sealed class ClipSaveJob
{
    public int Index { get; }
    public long StartFrame { get; }
    public long EndFrame { get; }
    public long TotalFrames => EndFrame - StartFrame;
    public DateTime ClipStartLocal { get; }
    public DateTimeOffset ClipStartOffset { get; }
    public string TempDir { get; }
    public IReadOnlyList<ChunkSlice> Slices { get; }

    public ClipSaveJob(int index, long startFrame, long endFrame, DateTime sessionStartLocal, string sessionWorkDir, IReadOnlyList<ChunkSlice> slices)
    {
        Index = index;
        StartFrame = startFrame;
        EndFrame = endFrame;
        ClipStartLocal = sessionStartLocal.AddSeconds(startFrame / (double)AudioConst.SampleRate);
        ClipStartOffset = new DateTimeOffset(ClipStartLocal);
        TempDir = Path.Combine(sessionWorkDir, $"save_{index:D4}");
        Slices = slices;
    }

    public void DiscardTemp()
    {
        try
        {
            if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Temporärer Speicherordner konnte nicht gelöscht werden: " + TempDir, ex);
        }
    }
}
