namespace ClipStudio.Core;

public enum TrackKind
{
    Mic = 0,
    Discord = 1,
    Spotify = 2,
    Pc = 3
}

public static class AudioConst
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int FloatsPerFrame = 2;
    public const int BytesPerFrame = 8; // 2 channels * float32
    public const long FramesPerMinute = 60L * SampleRate;

    /// <summary>Kürzeste Länge, die als eigener Clip gespeichert wird (0,5 Sekunden).</summary>
    public const long MinClipFrames = 24000;

    public const int SourceTrackCount = 4;
    public static readonly string[] TrackDisplayNames = ["Microphone", "Discord", "Spotify", "PC Audio"];
    public static readonly string[] AudioTrackTitles = ["Mix", "Microphone", "Discord", "Spotify", "PC Audio"];
    public static readonly string[] StemFileNames = ["mikrofon.wav", "discord.wav", "spotify.wav", "pc-audio.wav"];
}

public sealed class CaptureOptions
{
    /// <summary>MMDevice-ID des Mikrofons. null = Standard-Aufnahmegerät.</summary>
    public string? MicDeviceId { get; set; }
    public bool MicEnabled { get; set; } = true;
    public bool DiscordEnabled { get; set; } = true;
    public bool SpotifyEnabled { get; set; } = true;
    public bool PcEnabled { get; set; } = true;
    public bool MicNoiseGate { get; set; } = false;
    /// <summary>Noise gate threshold in dBFS (-70..-5); the gate closes 10 dB below this value.</summary>
    public int MicNoiseGateThresholdDb { get; set; } = -42;

    /// <summary>Länge eines Clips in Frames bei 48 kHz. Standard: 5 Minuten.</summary>
    public long ClipLengthFrames { get; set; } = 5 * AudioConst.FramesPerMinute;

    /// <summary>Nur für Tests: Name des Prozesses, der als "Discord" behandelt wird.</summary>
    public string? ProcessNameOverride { get; set; }
    /// <summary>Nur für Tests: Name des Prozesses, der als "Spotify" behandelt wird.</summary>
    public string? SpotifyProcessNameOverride { get; set; }
}

public sealed class OutputOptions
{
    /// <summary>Zielordner für die fertigen Master-MKVs (Bibliotheks-Clips-Ordner).</summary>
    public string OutputDirectory { get; set; } = string.Empty;
    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public AudioCodecKind AudioCodec { get; set; } = AudioCodecKind.Opus;
    public int AudioBitrateKbps { get; set; } = 128;
    public bool CreateMultitrackMkv { get; set; } = true; // Kompatibilität/ignoriert
    public bool SaveStemWavs { get; set; } // Kompatibilität/ignoriert
}

public sealed record DiscordProcessInfo(int Pid, string ProcessName, string DisplayName, DateTime? StartTime);

public sealed class ClipResult
{
    public required string FolderPath { get; init; }
    public required string MkvPath { get; init; }
    public required string Title { get; init; }
    public required string Id { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public double DurationSeconds { get; init; }
    public long SizeBytes { get; init; }
    public int VideoTrackCount { get; init; }
    public int AudioTrackCount { get; init; }
    public string Mode { get; init; } = "replay";
    public string Source { get; init; } = "clipstudio";
    public string Monitors { get; init; } = string.Empty;
    public string? Warning { get; init; }
    public float MixScale { get; init; } = 1f;
}

public sealed class LiveStatus
{
    public bool IsRunning { get; init; }
    public bool IsContinuous { get; init; }
    public long RecordedFrames { get; init; }
    public long CurrentClipElapsedFrames { get; init; }
    public long CurrentClipLengthFrames { get; init; }
    public long NextClipInFrames { get; init; }
    public int ActiveClipNumber { get; init; }
    public int CompletedClips { get; init; }
    public int PendingFinalizations { get; init; }
    public int? DiscordPid { get; init; }
    public int? SpotifyPid { get; init; }
    public long RamBytes { get; init; }
    public int VideoTrackCount { get; init; }
}

public enum EngineNoticeLevel
{
    Info,
    Warning,
    Error
}

public sealed record EngineNotice(EngineNoticeLevel Level, string Message, Exception? Exception = null);

public sealed record MeterSnapshot(float[] MeterPeak, float[] WavePeak);

public sealed class DeviceInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool IsDefault { get; init; }
}
