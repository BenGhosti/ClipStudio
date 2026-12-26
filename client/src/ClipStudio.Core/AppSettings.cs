using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipStudio.Core;

/// <summary>
/// Programmeinstellungen. Liegen im Datenordner (config\settings.json), nicht im Installationsordner.
/// Clip-Metadaten liegen ausschließlich in den MKVs; die Bibliothek wird daraus neu aufgebaut.
/// </summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 2;
    public bool SetupCompleted { get; set; }

    // Audioquellen
    public string? MicDeviceId { get; set; }
    public bool MicEnabled { get; set; } = true;
    public bool DiscordEnabled { get; set; } = true;
    public bool SpotifyEnabled { get; set; } = true;
    public bool PcEnabled { get; set; } = true;
    public int MicGain { get; set; } = 100;
    public int DiscordGain { get; set; } = 100;
    public int SpotifyGain { get; set; } = 100;
    public int PcGain { get; set; } = 100;

    // Video / Qualität / Puffer
    public VideoSettings Video { get; set; } = new();
    public int ClipLengthSeconds { get; set; } = 300;

    // Hotkey (Win32: MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8; Key = virtueller Tastencode)
    public uint HotkeyModifiers { get; set; } = 0;
    public uint HotkeyKey { get; set; } = 0x78; // F9

    // Clip-Sound
    public bool ClipSoundEnabled { get; set; } = true;
    public string ClipSoundPath { get; set; } = string.Empty; // leer = eingebauter Sound
    public int ClipSoundVolume { get; set; } = 35;

    // Overlay
    public bool OverlayEnabled { get; set; } = false;
    public string OverlayText { get; set; } = "Clipped!";

    // Vorschau-Ton bei Hover-Vorschau in der Bibliothek (Standard: stumm)
    public bool PreviewSoundEnabled { get; set; } = false;
    public int PreviewHoverDelayMs { get; set; } = 300;
    public int PreviewSoundVolume { get; set; } = 100;

    // Mikrofon: Noise Gate (reduziert Hintergrundgeräusche in Sprechpausen)
    public bool MicNoiseGateEnabled { get; set; } = false;
    public int MicNoiseGateThresholdDb { get; set; } = -42;

    // Updates: automatisch im Hintergrund herunterladen
    public bool AutoUpdateEnabled { get; set; } = true;

    // Bibliothek: Ansicht (Raster/Liste) und Kartengröße (0 klein, 1 mittel, 2 groß)
    public bool LibraryListView { get; set; } = false;
    public int LibraryCardSize { get; set; } = 1;

    public bool AutostartWithWindows { get; set; } = false;

    // Zuletzt verwendeter Medal-Ordner (Import)
    public string? LastMedalFolder { get; set; }

    // ClipStudio Cloud (Zwei-Medien-Bibliothek: dieser PC + Server)
    public CloudSettings Cloud { get; set; } = new();

    [JsonIgnore]
    public AudioCodecKind AudioCodec
    {
        get => Video.AudioCodec;
        set => Video.AudioCodec = value;
    }

    [JsonIgnore]
    public int AudioBitrateKbps
    {
        get => Video.AudioBitrateKbps;
        set => Video.AudioBitrateKbps = value;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static AppSettings CreateDefault()
    {
        var s = new AppSettings();
        s.Normalize();
        return s;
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
            Log.Warn("Settings could not be loaded – using defaults.", ex);
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                    File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".corrupt", overwrite: true);
            }
            catch { /* egal */ }
            return CreateDefault();
        }
    }

    public AppSettings Clone()
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions) ?? CreateDefault();
        copy.Normalize();
        return copy;
    }

    public void Normalize()
    {
        MicGain = Math.Clamp(MicGain, 0, 200);
        DiscordGain = Math.Clamp(DiscordGain, 0, 200);
        SpotifyGain = Math.Clamp(SpotifyGain, 0, 200);
        PcGain = Math.Clamp(PcGain, 0, 200);

        ClipLengthSeconds = Math.Clamp(ClipLengthSeconds, 1, 7200);
        Video ??= new VideoSettings();
        Video.Normalize();
        Video.ClipLengthSeconds = ClipLengthSeconds;

        if (HotkeyKey == 0) HotkeyKey = 0x78;
        HotkeyModifiers &= 0x000F;
        ClipSoundVolume = Math.Clamp(ClipSoundVolume, 0, 100);
        PreviewHoverDelayMs = Math.Clamp(PreviewHoverDelayMs, 50, 2000);
        PreviewSoundVolume = Math.Clamp(PreviewSoundVolume, 0, 100);
        LibraryCardSize = Math.Clamp(LibraryCardSize, 0, 2);
        MicNoiseGateThresholdDb = Math.Clamp(MicNoiseGateThresholdDb, -70, -5);
        ClipSoundPath ??= string.Empty;
        if (string.IsNullOrWhiteSpace(OverlayText)) OverlayText = "Clipped!";
        if (OverlayText.Length > 40) OverlayText = OverlayText[..40];

        Cloud ??= new CloudSettings();
        Cloud.Normalize();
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
            Log.Warn("Settings could not be saved.", ex);
        }
    }
}
