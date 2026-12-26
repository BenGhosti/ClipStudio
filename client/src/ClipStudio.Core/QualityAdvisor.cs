namespace ClipStudio.Core;

/// <summary>
/// Bitraten-Empfehlungen, Ampel-Bewertung (grün/gelb/rot) und Größen-/RAM-Schätzungen.
/// Die Schwellen orientieren sich an Bits pro Pixel und Frame (bpp) und werden später
/// anhand des Haupt-PC-Benchmarks feinjustiert.
/// </summary>
public static class QualityAdvisor
{
    public static (int Width, int Height) GetOutputSize(MonitorInfo monitor, double scale)
    {
        if (scale <= 0.01 || scale >= 0.999) return (monitor.Width, monitor.Height);
        int w = (int)Math.Round(monitor.Width * scale / 2.0) * 2;
        int h = (int)Math.Round(monitor.Height * scale / 2.0) * 2;
        return (Math.Max(2, w), Math.Max(2, h));
    }

    public static double GetPresetBpp(VideoCodecKind codec, QualityPreset preset)
    {
        return (codec, preset) switch
        {
            (VideoCodecKind.H264, QualityPreset.SpaceSaving) => 0.045,
            (VideoCodecKind.H264, QualityPreset.Balanced) => 0.085,
            (VideoCodecKind.H264, QualityPreset.High) => 0.150,

            (VideoCodecKind.Hevc, QualityPreset.SpaceSaving) => 0.030,
            (VideoCodecKind.Hevc, QualityPreset.Balanced) => 0.060,
            (VideoCodecKind.Hevc, QualityPreset.High) => 0.110,

            (VideoCodecKind.Av1, QualityPreset.SpaceSaving) => 0.022,
            (VideoCodecKind.Av1, QualityPreset.Balanced) => 0.045,
            (VideoCodecKind.Av1, QualityPreset.High) => 0.080,
            _ => 0.060
        };
    }

    /// <summary>Empfohlene Video-Bitrate in Mbit/s für einen Videostream.</summary>
    public static double GetBitrateMbps(VideoCodecKind codec, QualityPreset preset, int customBitrateMbps, int width, int height, int fps)
    {
        if (preset == QualityPreset.Custom)
        {
            return Math.Clamp(customBitrateMbps, 1, 100);
        }
        double bpp = GetPresetBpp(codec, preset);
        double mbps = bpp * width * height * fps / 1_000_000.0;
        return Math.Clamp(Math.Round(mbps * 2.0) / 2.0, 0.5, 100.0);
    }

    public static (double LowRed, double LowYellow, double HighYellow, double HighRed) Thresholds(VideoCodecKind codec)
    {
        return codec switch
        {
            VideoCodecKind.H264 => (0.030, 0.050, 0.220, 0.400),
            VideoCodecKind.Hevc => (0.020, 0.035, 0.160, 0.300),
            VideoCodecKind.Av1 => (0.015, 0.025, 0.120, 0.220),
            _ => (0.020, 0.035, 0.160, 0.300)
        };
    }

    public static QualityAssessment Evaluate(VideoCodecKind codec, int width, int height, int fps, double videoBitrateMbps,
        int audioBitrateKbps = 128, AudioCodecKind audioCodec = AudioCodecKind.Opus, int clipLengthSeconds = 300, int videoTrackCount = 1, bool includeVideoRam = true)
    {
        width = Math.Max(2, width);
        height = Math.Max(2, height);
        fps = Math.Max(1, fps);
        videoBitrateMbps = Math.Clamp(videoBitrateMbps, 0.1, 500.0);

        double bpp = videoBitrateMbps * 1_000_000.0 / (width * height * (double)fps);
        var (lowRed, lowYellow, highYellow, highRed) = Thresholds(codec);
        QualityRating rating;
        string text;
        if (bpp < lowRed)
        {
            rating = QualityRating.Red;
            text = "Bitrate far too low – heavy blockiness/blur";
        }
        else if (bpp < lowYellow)
        {
            rating = QualityRating.Yellow;
            text = "Rather low – visible artifacts during heavy motion";
        }
        else if (bpp > highRed)
        {
            rating = QualityRating.Red;
            text = "Unnecessarily high – wastes storage, hardly any quality gain";
        }
        else if (bpp > highYellow)
        {
            rating = QualityRating.Yellow;
            text = "Generous – good quality, but above the sensible range";
        }
        else
        {
            rating = QualityRating.Green;
            text = "Reasonable – good quality at a sensible size";
        }

        double audioTotalMbps = audioCodec == AudioCodecKind.Flac ? 1.9 : audioBitrateKbps * 5 / 1000.0; // 5 Audiospuren
        double total = videoBitrateMbps + audioTotalMbps;
        double gbPerMin = total * 60.0 / 8.0 / 1024.0;

        // Realistic RAM footprint: every audio source is buffered as raw float32 stereo (48 kHz) in RAM for the whole
        // clip length, the video GOP ring keeps the encoded stream (+ TS packetization overhead), and the process
        // (UI, .NET, FFmpeg encoders/decoders, GPU staging) adds a fixed working-set overhead.
        double seconds = Math.Max(1, clipLengthSeconds);
        double audioRamMb = seconds * AudioConst.SampleRate * AudioConst.Channels * 4.0 * AudioConst.SourceTrackCount / (1024.0 * 1024.0);
        double perVideoTrackMb = includeVideoRam
            ? videoBitrateMbps * 1_000_000.0 * seconds / 8.0 / (1024.0 * 1024.0) * 1.12
            : 0;
        double videoRamMb = perVideoTrackMb * Math.Max(0, videoTrackCount);
        double overheadMb = 300 + (includeVideoRam ? Math.Max(0, videoTrackCount - 1) * 80 : 0);
        double bufferMb = audioRamMb + videoRamMb;
        double ramMb = bufferMb + overheadMb;

        return new QualityAssessment
        {
            Rating = rating,
            Text = text,
            VideoBitrateMbps = videoBitrateMbps,
            TotalBitrateMbps = total,
            GbPerMinute = gbPerMin,
            EstimatedRamMb = ramMb,
            BufferRamMb = bufferMb,
            AudioRamMb = audioRamMb,
            VideoRamMb = videoRamMb,
            AppOverheadMb = overheadMb
        };
    }

    public static string CodecDisplayName(VideoCodecKind codec) => codec switch
    {
        VideoCodecKind.H264 => "H.264",
        VideoCodecKind.Hevc => "H.265 / HEVC",
        VideoCodecKind.Av1 => "AV1",
        _ => codec.ToString()
    };

    public static string PresetDisplayName(QualityPreset preset) => preset switch
    {
        QualityPreset.SpaceSaving => "Space-saving",
        QualityPreset.Balanced => "Balanced",
        QualityPreset.High => "High quality",
        QualityPreset.Custom => "Custom",
        _ => preset.ToString()
    };

    public static string AudioCodecDisplayName(AudioCodecKind codec) => codec switch
    {
        AudioCodecKind.Opus => "Opus",
        AudioCodecKind.Aac => "AAC",
        AudioCodecKind.Flac => "FLAC (lossless)",
        _ => codec.ToString()
    };
}
