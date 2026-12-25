namespace ClipStudio.Core;

/// <summary>Zeitliche Einordnung eines einzelnen Capture-Streams in die gemeinsame Aufnahme-Timeline.</summary>
internal sealed class SourceTimeline
{
    public TrackKind Track { get; }
    public bool Anchored { get; set; }
    public long NextFrame { get; set; }
    public double ExpectedQpcTicks { get; set; }

    public SourceTimeline(TrackKind track)
    {
        Track = track;
    }
}
