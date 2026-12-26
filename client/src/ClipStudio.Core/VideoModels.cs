namespace ClipStudio.Core;

public enum VideoCodecKind
{
    H264,
    Hevc,
    Av1
}

public enum EncoderMode
{
    Auto,
    Hardware,
    Software
}

public enum QualityPreset
{
    SpaceSaving,
    Balanced,
    High,
    Custom
}

public enum AudioCodecKind
{
    Opus,
    Aac,
    Flac
}

public enum QualityRating
{
    Green,
    Yellow,
    Red
}

public enum CaptureMode
{
    Off,
    Replay,
    Continuous
}

public sealed class MonitorInfo
{
    /// <summary>DXGI-output_index, entspricht ddagrab=output_idx=N.</summary>
    public int Index { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }
    public int Left { get; init; }
    public int Top { get; init; }
    public bool IsPrimary { get; init; }

    public override string ToString() => $"{Label} ({Width}x{Height})";
}

public sealed class VideoSettings
{
    public bool Enabled { get; set; }
    public List<int> MonitorIndices { get; set; } = [];
    public int Fps { get; set; } = 60;
    public int GopSeconds { get; set; } = 2;
    public VideoCodecKind Codec { get; set; } = VideoCodecKind.Hevc;
    public EncoderMode EncoderMode { get; set; } = EncoderMode.Auto;
    public QualityPreset Preset { get; set; } = QualityPreset.Balanced;
    public int CustomBitrateMbps { get; set; } = 8;
    public double Scale { get; set; } = 1.0;
    public int VideoRamBudgetMb { get; set; } = 2048;
    public AudioCodecKind AudioCodec { get; set; } = AudioCodecKind.Opus;
    public int AudioBitrateKbps { get; set; } = 128;
    public int ClipLengthSeconds { get; set; } = 300;

    public void Normalize()
    {
        MonitorIndices ??= [];
        MonitorIndices = MonitorIndices.Distinct().OrderBy(i => i).ToList();
        Fps = Math.Clamp(Fps, 15, 120);
        GopSeconds = Math.Clamp(GopSeconds, 1, 10);
        CustomBitrateMbps = Math.Clamp(CustomBitrateMbps, 1, 100);
        VideoRamBudgetMb = Math.Clamp(VideoRamBudgetMb, 256, 32768);
        AudioBitrateKbps = Math.Clamp(AudioBitrateKbps, 48, 512);
        ClipLengthSeconds = Math.Clamp(ClipLengthSeconds, 1, 7200);
        Scale = Scale switch
        {
            >= 0.875 => 1.0,
            >= 0.625 => 0.75,
            _ => 0.5
        };
    }

    public VideoSettings Clone()
    {
        return new VideoSettings
        {
            Enabled = Enabled,
            MonitorIndices = [.. MonitorIndices],
            Fps = Fps,
            GopSeconds = GopSeconds,
            Codec = Codec,
            EncoderMode = EncoderMode,
            Preset = Preset,
            CustomBitrateMbps = CustomBitrateMbps,
            Scale = Scale,
            VideoRamBudgetMb = VideoRamBudgetMb,
            AudioCodec = AudioCodec,
            AudioBitrateKbps = AudioBitrateKbps,
            ClipLengthSeconds = ClipLengthSeconds
        };
    }
}

public sealed class QualityAssessment
{
    public QualityRating Rating { get; init; }
    public string Text { get; init; } = string.Empty;
    public double VideoBitrateMbps { get; init; }
    public double TotalBitrateMbps { get; init; }
    public double GbPerMinute { get; init; }
    public double EstimatedRamMb { get; init; }
    public double BufferRamMb { get; init; }
    public double AudioRamMb { get; init; }
    public double VideoRamMb { get; init; }
    public double AppOverheadMb { get; init; }
    public string Summary => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0} Mbit/s · {1:0.00} GB/min · RAM ~{2:0} MB (buffer {3:0} + app)", TotalBitrateMbps, GbPerMinute, EstimatedRamMb, BufferRamMb);
}
