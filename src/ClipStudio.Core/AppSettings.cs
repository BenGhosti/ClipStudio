using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipStudio.Core;

public sealed class AppSettings
{
    public string OutputDirectory { get; set; } = string.Empty;
    public int ClipLengthSeconds { get; set; } = 300;
    public string? MicDeviceId { get; set; }
    public bool MicEnabled { get; set; } = true;
    public bool DiscordEnabled { get; set; } = true;
    public bool PcEnabled { get; set; } = true;
    public int MicGain { get; set; } = 100;
    public int DiscordGain { get; set; } = 100;
    public int PcGain { get; set; } = 100;
    public bool CreateMultitrackMkv { get; set; } = true;
    public bool SaveStemWavs { get; set; }
    public List<ClipHistoryEntry> RecentClips { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static AppSettings CreateDefault()
    {
        return new AppSettings
        {
            OutputDirectory = AppPaths.DefaultOutputDir
        };
    }

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFile)) return CreateDefault();
            string json = File.ReadAllText(AppPaths.SettingsFile);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded == null) return CreateDefault();
            loaded.Normalize();
            return loaded;
        }
        catch (Exception ex)
        {
            Log.Warn("Einstellungen konnten nicht geladen werden – Standardwerte werden verwendet.", ex);
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".defekt", overwrite: true);
                }
            }
            catch { /* egal */ }
            return CreateDefault();
        }
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            OutputDirectory = AppPaths.DefaultOutputDir;
        }
        if (ClipLengthSeconds <= 0) ClipLengthSeconds = 300;
        ClipLengthSeconds = Math.Clamp(ClipLengthSeconds, 1, 7200);
        MicGain = Math.Clamp(MicGain, 0, 200);
        DiscordGain = Math.Clamp(DiscordGain, 0, 200);
        PcGain = Math.Clamp(PcGain, 0, 200);
        RecentClips ??= [];
        if (RecentClips.Count > 40) RecentClips = RecentClips.Take(40).ToList();
        foreach (var c in RecentClips)
        {
            c.StemWavPaths ??= [];
        }
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureDirectories();
            Normalize();
            string json = JsonSerializer.Serialize(this, JsonOptions);
            string tmp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Einstellungen konnten nicht gespeichert werden.", ex);
        }
    }
}

public sealed class ClipHistoryEntry
{
    public string FolderPath { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public double DurationSeconds { get; set; }
    public string? MixWavPath { get; set; }
    public string? MultiTrackMkvPath { get; set; }
    public string[] StemWavPaths { get; set; } = [];
    public long SizeBytes { get; set; }
    public bool MultiTrackAvailable { get; set; }
    public string? Warning { get; set; }

    public static ClipHistoryEntry FromResult(ClipResult r)
    {
        return new ClipHistoryEntry
        {
            FolderPath = r.FolderPath,
            Title = r.Title,
            StartedAt = r.StartedAt,
            DurationSeconds = r.DurationSeconds,
            MixWavPath = r.MixWavPath,
            MultiTrackMkvPath = r.MultiTrackMkvPath,
            StemWavPaths = r.StemWavPaths.ToArray(),
            SizeBytes = r.SizeBytes,
            MultiTrackAvailable = r.MultiTrackAvailable,
            Warning = r.Warning
        };
    }

    public ClipResult ToResult()
    {
        return new ClipResult
        {
            FolderPath = FolderPath,
            Title = Title,
            StartedAt = StartedAt,
            DurationSeconds = DurationSeconds,
            MixWavPath = MixWavPath,
            MultiTrackMkvPath = MultiTrackMkvPath,
            StemWavPaths = StemWavPaths,
            SizeBytes = SizeBytes,
            MultiTrackAvailable = MultiTrackAvailable,
            Warning = Warning
        };
    }
}
