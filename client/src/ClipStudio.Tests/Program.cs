using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ClipStudio.Core;

namespace ClipStudio.Tests;

/// <summary>
/// Stille Integrationstests für ClipStudio v2 (Audio/Video-Clip-Puffer, Master-MKV, Bibliothek,
/// Export, Medal-Import). Es wird nie Ton abgespielt: Audio kommt passiv aus der laufenden
/// Systemwiedergabe (oder bleibt stumm) und wird nie selbst erzeugt/ausgegeben.
/// </summary>
internal static class Program
{
    private const double Sr = 48000.0;
    private static string _testRoot = string.Empty;
    private static string _dataDir = string.Empty;
    private static string _ffmpeg = string.Empty;
    private static string _ffprobe = string.Empty;
    private static int _failures;
    private static int _passed;
    private static int _skipped;
    private static string _mainClipId = string.Empty;
    private static string _mainClipPath = string.Empty;
    private static string _mainClipMonitors = string.Empty;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool keep = args.Contains("--keep");
        _testRoot = Path.Combine(Path.GetTempPath(), "ClipStudioTestsV2");
        try { if (Directory.Exists(_testRoot)) Directory.Delete(_testRoot, recursive: true); } catch { /* egal */ }
        Directory.CreateDirectory(_testRoot);
        _dataDir = Path.Combine(_testRoot, "data");

        try
        {
            _ffmpeg = FfmpegLocator.Find(true) ?? throw new InvalidOperationException("FFmpeg was not found.");
            _ffprobe = FfmpegLocator.FindFfprobe() ?? Path.Combine(Path.GetDirectoryName(_ffmpeg)!, "ffprobe.exe");
            if (!File.Exists(_ffprobe)) throw new InvalidOperationException("ffprobe was not found.");
            AppPaths.SetDataDir(_dataDir, persist: false);
            AppPaths.EnsureDirectories();
            Console.WriteLine($"FFmpeg:  {_ffmpeg}");
            Console.WriteLine($"ffprobe: {_ffprobe}");
            Console.WriteLine($"Daten:   {_dataDir}\n");

            // Headless CI runners have no desktop duplication (ddagrab), so tests that need a live capture are skipped
            // there; the full suite (including replay/trim/export on the captured master) runs locally on a desktop.
            bool headless = string.Equals(Environment.GetEnvironmentVariable("CLIPSTUDIO_TEST_HEADLESS"), "1", StringComparison.Ordinal);

            await RunTest("Settings & data folder (v2, schema 2)", TestSettingsAndPaths);
            await RunTest("Quality advisor: presets, traffic light, GB/min & RAM estimate", TestQualityAdvisor);
            await RunTest("File naming & automatic titles from monitors", TestNaming);
            await RunTest("FFmpeg/encoder detection (hardware/software, cache)", TestEncoders);
            await RunTest("DXGI monitor enumeration", TestMonitors);
            await RunTest("Medal scanner ignores Top Clips, editor\\ and Imported", TestMedalScannerFilters);
            if (headless)
            {
                foreach (string name in new[]
                {
                    "Replay with video+audio: RAM buffer → master MKV with tags → library.db",
                    "Library: rebuild from MKVs, moving, external MKV, renaming",
                    "Clip trim (overwrite original) + robust Unicode/emoji clip names",
                    "Export: MP4 (H.264/AAC) & MKV (video copy/Opus), master stays untouched",
                    "Thumbnails and FFmpeg preview/audio-mix commands (silent)",
                    "Audio-only export (soundboard): WAV/MP3/OGG/FLAC/M4A + time range",
                    "Storage: usage stats, clear cache, move data folder + rebuild index",
                    "Medal multi-track import: Game/Microphone/Discord audio tracks kept + mixed",
                })
                {
                    _skipped++;
                    Console.WriteLine($"[SKIP] {name}: CLIPSTUDIO_TEST_HEADLESS=1 (needs live desktop capture)");
                }
            }
            else
            {
                await RunTest("Replay with video+audio: RAM buffer → master MKV with tags → library.db", TestReplayVideoAudioMaster);
                await RunTest("Library: rebuild from MKVs, moving, external MKV, renaming", TestLibraryRebuildAndRename);
                await RunTest("Clip trim (overwrite original) + robust Unicode/emoji clip names", TestClipTrimAndUnicodeNames);
                await RunTest("Export: MP4 (H.264/AAC) & MKV (video copy/Opus), master stays untouched", TestExport);
            }
            await RunTest("Continuous recording: exactly one MKV per session, F9 disabled", TestContinuous);
            await RunTest("Titles: 'Untitled' detection and library filters/sorting", TestTitlesAndQuery);
            await RunTest("Cloud: settings/token, merge, presence/device filters, retention rules, clip sources", TestCloudLogic);
            await RunTest("Cloud integration: client upload/list/thumb/stream/export/PATCH/DELETE + upload queue", TestCloudIntegration);
            await RunTest("Medal v4 library database: custom clip names mapped during import scan", TestMedalLibraryTitles);
            if (!headless)
            {
                await RunTest("Thumbnails and FFmpeg preview/audio-mix commands (silent)", TestThumbnailsAndMediaCommands);
            }
            await RunTest("Time text parsing (seconds / m:ss)", TestTimeText);
            if (!headless)
            {
                await RunTest("Audio-only export (soundboard): WAV/MP3/OGG/FLAC/M4A + time range", TestAudioOnlyExport);
                await RunTest("Storage: usage stats, clear cache, move data folder + rebuild index", TestStorageManagement);
            }
            await RunTest("Medal import: remux, compress, no duplicates, checkup & re-import", TestMedalImport);
            if (!headless) await RunTest("Medal multi-track import: Game/Microphone/Discord audio tracks kept + mixed", TestMedalMultiTrackImport);
            await RunTest("New settings defaults/normalization + storage analyzer (largest + duplicates)", TestNewSettingsAndStorageAnalyzer);
            await RunTest("Spotify stem separation: PC Audio excludes the separately captured Spotify track", TestSpotifyStemSeparation);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FATAL: " + ex);
            _failures++;
        }
        finally
        {
            try { AppPaths.SetDataDir(Path.Combine(Path.GetTempPath(), "ClipStudioTestsV2_restore"), persist: false); } catch { /* egal */ }
            if (!keep)
            {
                try { Directory.Delete(_testRoot, recursive: true); } catch { /* egal */ }
                try { Directory.Delete(Path.Combine(Path.GetTempPath(), "ClipStudioTestsV2_restore"), true); } catch { /* egal */ }
            }
            else
            {
                Console.WriteLine("\nTest files kept at: " + _testRoot);
            }
        }

        Console.WriteLine($"\n{_passed} passed, {_skipped} skipped, {_failures} failed");
        Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} TEST(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ Harness

    private static async Task RunTest(string name, Func<Task> body)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await body();
            _passed++;
            Console.WriteLine($"[OK]   {name} ({sw.Elapsed.TotalSeconds:0.0}s)");
        }
        catch (SkipException ex)
        {
            _skipped++;
            Console.WriteLine($"[SKIP] {name}: {ex.Message}");
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine($"[FAIL] {name} ({sw.Elapsed.TotalSeconds:0.0}s)\n       {ex.Message}");
            if (ex is not TestFailure) Console.WriteLine("       " + ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim());
        }
    }

    private sealed class SkipException(string message) : Exception(message);

    private sealed class TestFailure(string message) : Exception(message);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new TestFailure(message);
    }

    private static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new TestFailure($"{what}: expected '{expected}', actual '{actual}'");
    }

    private static string Sha256(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    // ------------------------------------------------------------------ Tests

    private static Task TestSettingsAndPaths()
    {
        var def = AppSettings.CreateDefault();
        Equal(2, def.SchemaVersion, "SchemaVersion");
        Equal(false, def.OverlayEnabled, "overlay off by default");
        Equal(0u, def.HotkeyModifiers, "default hotkey modifiers");
        Equal(0x78u, def.HotkeyKey, "default hotkey F9");
        Equal(300, def.ClipLengthSeconds, "default clip length 5 min");
        Equal(60, def.Video.Fps, "default FPS");
        Equal(VideoCodecKind.Hevc, def.Video.Codec, "default codec HEVC");
        Equal(QualityPreset.Balanced, def.Video.Preset, "default preset Balanced");
        Equal(AudioCodecKind.Opus, def.Video.AudioCodec, "default audio codec Opus");
        Equal(false, def.Video.Enabled, "video off by default");

        Check(Directory.Exists(AppPaths.ConfigDir) && Directory.Exists(AppPaths.ClipsDir) && Directory.Exists(AppPaths.CacheDir) && Directory.Exists(AppPaths.LogsDir),
            "data folder structure (clips, config, cache, logs) missing");
        Equal(Path.Combine(_dataDir, "library.db"), AppPaths.LibraryDbPath, "library.db-Pfad");

        var s = def.Clone();
        s.ClipLengthSeconds = 120;
        s.HotkeyModifiers = 0x0002 | 0x0004;
        s.HotkeyKey = 0x77;
        s.ClipSoundEnabled = false;
        s.ClipSoundVolume = 12;
        s.ClipSoundPath = @"C:\tmp\pop.wav";
        s.OverlayEnabled = true;
        s.OverlayText = "Saved!";
        s.AutostartWithWindows = true;
        s.Video.Enabled = true;
        s.Video.MonitorIndices = [1, 0, 1];
        s.Video.Codec = VideoCodecKind.Av1;
        s.Video.AudioCodec = AudioCodecKind.Flac;
        s.Video.AudioBitrateKbps = 192;
        s.Video.Preset = QualityPreset.Custom;
        s.Video.CustomBitrateMbps = 17;
        s.MicGain = 250; // wird auf 200 begrenzt
        s.MicEnabled = false;
        s.SetupCompleted = true;
        s.Save();

        var loaded = AppSettings.Load();
        Equal(120, loaded.ClipLengthSeconds, "ClipLengthSeconds loaded");
        Equal(120, loaded.Video.ClipLengthSeconds, "Video.ClipLengthSeconds gespiegelt");
        Equal(0x0006u, loaded.HotkeyModifiers, "Hotkey-Modifikatoren");
        Equal(0x77u, loaded.HotkeyKey, "Hotkey-Taste");
        Equal(false, loaded.ClipSoundEnabled, "Clip-Sound");
        Equal(12, loaded.ClipSoundVolume, "clip sound volume");
        Equal(@"C:\tmp\pop.wav", loaded.ClipSoundPath, "clip sound file");
        Equal(true, loaded.OverlayEnabled, "Overlay");
        Equal("Saved!", loaded.OverlayText, "overlay text");
        Equal(true, loaded.AutostartWithWindows, "Autostart");
        Equal(VideoCodecKind.Av1, loaded.Video.Codec, "Video-Codec");
        Equal(AudioCodecKind.Flac, loaded.Video.AudioCodec, "Audio-Codec");
        Equal(192, loaded.Video.AudioBitrateKbps, "Audio-Bitrate");
        Equal(QualityPreset.Custom, loaded.Video.Preset, "Preset");
        Equal(17, loaded.Video.CustomBitrateMbps, "Custom-Bitrate");
        Equal("0,1", string.Join(",", loaded.Video.MonitorIndices), "Monitor-Indizes normalisiert");
        Equal(200, loaded.MicGain, "MicGain begrenzt");
        Equal(false, loaded.MicEnabled, "MicEnabled");
        var clone = loaded.Clone();
        clone.Video.MonitorIndices.Add(5);
        Equal(2, loaded.Video.MonitorIndices.Count, "clone is independent");

        File.WriteAllText(AppPaths.SettingsFile, "{ kaputt");
        var fallback = AppSettings.Load();
        Equal(300, fallback.ClipLengthSeconds, "corrupt settings fall back to defaults");
        Check(File.Exists(AppPaths.SettingsFile + ".corrupt"), "corrupt settings file is backed up");
        try { File.Delete(AppPaths.SettingsFile + ".corrupt"); } catch { /* egal */ }
        def.Save();
        return Task.CompletedTask;
    }

    private static Task TestQualityAdvisor()
    {
        double space = QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.SpaceSaving, 8, 1920, 1080, 60);
        double balanced = QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.Balanced, 8, 1920, 1080, 60);
        double high = QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.High, 8, 1920, 1080, 60);
        Check(space < balanced && balanced < high, $"presets must increase ({space}/{balanced}/{high})");
        Equal(8.0, QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.Custom, 8, 1920, 1080, 60), "Custom-Bitrate");
        double hevc = QualityAdvisor.GetBitrateMbps(VideoCodecKind.Hevc, QualityPreset.Balanced, 8, 1920, 1080, 60);
        double av1 = QualityAdvisor.GetBitrateMbps(VideoCodecKind.Av1, QualityPreset.Balanced, 8, 1920, 1080, 60);
        Check(av1 < hevc && hevc < balanced, $"AV1 < HEVC < H.264 at the same preset ({av1}/{hevc}/{balanced})");

        var green = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Green, green.Rating, "Balanced 1080p60 HEVC is green");
        var redLow = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, 0.5, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Red, redLow.Rating, "0.5 Mbit/s 1080p60 is red");
        var redHigh = QualityAdvisor.Evaluate(VideoCodecKind.H264, 1920, 1080, 60, 60, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Red, redHigh.Rating, "60 Mbit/s H.264 1080p60 is red");
        var yellow = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, 3.5, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Yellow, yellow.Rating, "3.5 Mbit/s HEVC 1080p60 is yellow");

        Check(green.GbPerMinute > 0 && green.EstimatedRamMb > 150, "GB/min and RAM estimate must be positive");
        var longer = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Opus, 600, 1);
        Check(longer.EstimatedRamMb > green.EstimatedRamMb + 250, "RAM estimate grows with clip length");
        var twoTracks = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Opus, 300, 2);
        Check(twoTracks.EstimatedRamMb > green.EstimatedRamMb + 200, "RAM estimate grows with monitor count");
        Console.WriteLine($"       HEVC balanced 1080p60: {hevc:0.0} Mbit/s, {green.GbPerMinute:0.00} GB/min, buffer {green.EstimatedRamMb:0} MB, 2 monitors {twoTracks.EstimatedRamMb:0} MB");
        var flac = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Flac, 300, 1);
        Check(flac.TotalBitrateMbps > green.TotalBitrateMbps, "FLAC increases the total bitrate");
        return Task.CompletedTask;
    }

    private static Task TestNaming()
    {
        var local = new DateTimeOffset(2026, 12, 25, 21, 5, 9, TimeSpan.FromHours(1));
        string file = ClipNaming.BuildFileName(local, "Main Monitor + Monitor 2", "a1b2c3d4e5f6");
        Equal("2026-12-25_21-05-09_Main_Monitor_+_Monitor_2_a1b2c3d4.mkv", file, "file name");
        Check(ClipNaming.SanitizeTitle("  Valorant: / Ranked?  ").IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "title must not contain invalid characters");
        Equal("Valorant_Ranked", ClipNaming.SanitizeTitle("Valorant: / Ranked?"), "title sanitizing");
        Equal("Main Monitor", ClipNaming.BuildMonitorTitle(["Main Monitor"]), "auto title single monitor");
        Equal("Main Monitor + Monitor 2", ClipNaming.BuildMonitorTitle(["Monitor 2", "Main Monitor"]), "auto title two monitors (sorted)");
        Equal("Monitor 2 + Monitor 3", ClipNaming.BuildMonitorTitle(["Monitor 3", "Monitor 2"]), "auto title without main monitor");
        Equal("Audio", ClipNaming.BuildMonitorTitle([]), "auto title without video");

        string dir = Path.Combine(_testRoot, "naming");
        Directory.CreateDirectory(dir);
        string f1 = Path.Combine(dir, file);
        File.WriteAllText(f1, "x");
        string f2 = ClipNaming.GetUniqueFilePath(dir, file);
        Equal("2026-12-25_21-05-09_Main_Monitor_+_Monitor_2_a1b2c3d4_2.mkv", Path.GetFileName(f2), "collision name");
        File.WriteAllText(f1, "y");
        File.WriteAllText(f2, "y");
        string f3 = ClipNaming.GetUniqueFilePath(dir, file);
        Equal("2026-12-25_21-05-09_Main_Monitor_+_Monitor_2_a1b2c3d4_3.mkv", Path.GetFileName(f3), "third collision name");
        return Task.CompletedTask;
    }

    private static Task TestEncoders()
    {
        var available = EncoderDetector.GetAvailable(_ffmpeg, forceRefresh: true);
        Check(available.Count > 0, "no encoders found");
        string names = string.Join(", ", available.Select(a => a.Name));
        Check(available.Any(a => a.Name == "libx264" && !a.Hardware), "libx264 (software) must be available: " + names);
        Check(available.Any(a => a.Name == "libx265" && !a.Hardware), "libx265 (software) must be available: " + names);
        Check(EncoderDetector.TestEncoder(_ffmpeg, "libx264"), "encoder test libx264");

        var h264 = EncoderDetector.Resolve(_ffmpeg, VideoCodecKind.H264, EncoderMode.Software);
        Equal("libx264", h264.Name, "H.264 software encoder");
        Equal(false, h264.Hardware, "H.264 software is not a hardware encoder");
        var hevcSw = EncoderDetector.Resolve(_ffmpeg, VideoCodecKind.Hevc, EncoderMode.Software);
        Check(hevcSw.Name is "libx265", "HEVC software encoder: " + hevcSw.Name);
        var auto = EncoderDetector.Resolve(_ffmpeg, VideoCodecKind.H264, EncoderMode.Auto);
        Check(!string.IsNullOrWhiteSpace(auto.Name) && !string.IsNullOrWhiteSpace(auto.DisplayName), "auto encoder H.264");
        Console.WriteLine("       available: " + names);
        Console.WriteLine($"       H.264 Auto → {auto.DisplayName} ({(auto.Hardware ? "Hardware" : "Software")})");
        return Task.CompletedTask;
    }

    private static Task TestMonitors()
    {
        var monitors = DxgiMonitorEnumerator.GetMonitors();
        Check(monitors.Count >= 1, "at least one monitor expected");
        Check(monitors.All(m => m.Width > 0 && m.Height > 0), "monitors need a resolution");
        Check(monitors.Any(m => m.IsPrimary), "one monitor must be marked as primary");
        Check(monitors.All(m => !string.IsNullOrWhiteSpace(m.Label)), "monitors need a label");
        foreach (var m in monitors) Console.WriteLine($"       {m.Index}: {m.Label} {m.Width}×{m.Height}{(m.IsPrimary ? " (primary)" : "")}");
        return Task.CompletedTask;
    }

    private static Task TestMedalScannerFilters()
    {
        string root = Path.Combine(_testRoot, "fakemedal");
        void Make(string rel) { string p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[64]); }
        Make(@"Clips\Valorant\MedalTVValorant20261225210000123.mp4");
        Make(@"Edits\MeinEdit.mp4");
        Make(@"Top Clips\Kopie.mp4");
        Make(@"editor\draft.mp4");
        Make(@"Imported\alt.mp4");
        Make(@"Clips\Thumbnails\cover.jpg");

        var both = MedalInventoryScanner.Scan(root, includeClips: true, includeEdits: true, clipsJsonPath: null);
        Equal(2, both.Entries.Count, "only Clips\\ + Edits\\ count");
        Equal(1, both.ClipsCount, "clip count");
        Equal(1, both.EditsCount, "edit count");
        Check(both.Entries.All(e => !e.RelativePath.Contains("Top Clips") && !e.RelativePath.Contains("editor") && !e.RelativePath.Contains("Imported")),
            "Top Clips/editor/Imported must not appear in the inventory");
        var clipEntry = both.Entries.Single(e => e.SourceKind == "clips");
        Equal("Valorant", clipEntry.Title, "title fallback from folder");
        Check(clipEntry.SourceId.StartsWith("medal-file-"), "stable file ID without clips.json");
        Check(clipEntry.RecordedAtLocal.Year == 2026 && clipEntry.RecordedAtLocal.Month == 12 && clipEntry.RecordedAtLocal.Day == 25, "time fallback from file name: " + clipEntry.RecordedAtLocal);

        var clipsOnly = MedalInventoryScanner.Scan(root, includeClips: true, includeEdits: false, clipsJsonPath: null);
        Equal(1, clipsOnly.Entries.Count, "clips only");
        var editsOnly = MedalInventoryScanner.Scan(root, includeClips: false, includeEdits: true, clipsJsonPath: null);
        Equal(1, editsOnly.Entries.Count, "edits only");

        string json = Path.Combine(root, "clips.json");
        File.WriteAllText(json, """
        {
          "11111111-2222-3333-4444-555555555555": {
            "GameTitle": "Valorant Ranked",
            "TimeCreated": 1798232400,
            "clipID": "clip-abc",
            "FilePath": "C:\\veraltet\\MedalTVValorant20261225210000123.mp4",
            "duration": 30.5,
            "metadata": { "bitrate": 16000 }
          },
          "99999999-2222-3333-4444-555555555555": {
            "GameTitle": "Deleted clip",
            "FilePath": "D:\\Medal\\Clips\\Gone\\missing.mp4"
          }
        }
        """);
        var withMeta = MedalInventoryScanner.Scan(root, true, true, json);
        var matched = withMeta.Entries.Single(e => e.SourceKind == "clips");
        Equal("11111111-2222-3333-4444-555555555555", matched.SourceId, "Medal UUID as stable source ID");
        Equal("Valorant Ranked", matched.Title, "title from clips.json");
        Equal("clip-abc", matched.MedalClipId ?? "", "clipID from clips.json");
        Check(matched.FromMetadata, "entry comes from metadata (stale path, matched by file name)");
        Check(withMeta.MetadataWithoutFile >= 1, "metadata entries without file are counted");
        Equal(2, withMeta.Entries.Count, "only existing files count");
        return Task.CompletedTask;
    }

    private sealed class ClipWaiter
    {
        private readonly ConcurrentQueue<ClipResult> _results = new();
        private readonly ConcurrentQueue<string> _errors = new();
        private readonly SemaphoreSlim _signal = new(0);
        public void OnClip(ClipResult r) { _results.Enqueue(r); _signal.Release(); }
        public void OnError(string title, Exception ex) { _errors.Enqueue(title + ": " + ex.Message); _signal.Release(); }
        public bool TryTake(out ClipResult? result) => _results.TryDequeue(out result);

        public async Task<ClipResult> NextAsync(int timeoutSeconds, string what)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < timeoutSeconds)
            {
                if (_results.TryDequeue(out var r)) return r;
                if (_errors.TryDequeue(out var err)) throw new TestFailure($"{what}: clip finalization failed: {err}");
                int remaining = (int)Math.Max(10, (timeoutSeconds - sw.Elapsed.TotalSeconds) * 1000);
                await _signal.WaitAsync(remaining);
            }
            throw new TestFailure($"{what}: timeout – no ClipFinalized after {timeoutSeconds}s");
        }
    }

    private static async Task TestReplayVideoAudioMaster()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        Check(lib.GetAll().Count == 0, "library should be empty at start");
        var monitors = DxgiMonitorEnumerator.GetMonitors();
        int mon = monitors.FirstOrDefault(m => m.IsPrimary)?.Index ?? monitors[0].Index;

        bool soundWasEnabled = false; // Clip-Sound ist in Tests grundsätzlich aus (keine hörbaren Töne)
        var settings = AppSettings.CreateDefault();
        settings.ClipSoundEnabled = soundWasEnabled;
        Equal(false, settings.ClipSoundEnabled, "Clip-Sound in Tests aus");

        await using var engine = new AudioEngine();
        var waiter = new ClipWaiter();
        engine.ClipFinalized += waiter.OnClip;
        engine.ClipFailed += waiter.OnError;
        engine.Notice += n => Console.WriteLine($"       notice ({n.Level}): {n.Message}");

        var vset = new VideoSettings
        {
            Enabled = true, MonitorIndices = [mon], Fps = 60, GopSeconds = 2,
            Codec = VideoCodecKind.Hevc, EncoderMode = EncoderMode.Auto, Preset = QualityPreset.Balanced,
            AudioCodec = AudioCodecKind.Opus, AudioBitrateKbps = 128, ClipLengthSeconds = 5, VideoRamBudgetMb = 1024
        };
        var cap = new CaptureOptions { MicEnabled = false, DiscordEnabled = true, PcEnabled = true, ClipLengthFrames = 5 * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = lib.ClipsDir, FfmpegPath = _ffmpeg, FfprobePath = _ffprobe, AudioCodec = AudioCodecKind.Opus, AudioBitrateKbps = 128 };

        var sw = Stopwatch.StartNew();
        await engine.StartAsync(cap, outOpt, vset, CaptureMode.Replay);
        Console.WriteLine($"       start (encoder detection + video track) in {sw.ElapsedMilliseconds} ms");
        var st0 = engine.GetLiveStatus();
        Check(st0.IsRunning && !st0.IsContinuous, "replay must be running");
        Equal(1, st0.VideoTrackCount, "video track count");

        await Task.Delay(2200);
        var st1 = engine.GetLiveStatus();
        await Task.Delay(4200);
        var st2 = engine.GetLiveStatus();
        Console.WriteLine($"       t≈2s: RAM {st1.RamBytes / 1048576.0:0} MB / buffer {st1.CurrentClipElapsedFrames / Sr:0.0}s, t≈6s: RAM {st2.RamBytes / 1048576.0:0} MB / buffer {st2.CurrentClipElapsedFrames / Sr:0.0}s, videoTracks={st2.VideoTrackCount}");
        Check(st2.RecordedFrames > 5 * Sr, $"after ~6s more than 5s must be recorded (actual {st2.RecordedFrames / Sr:0.0}s)");
        Check(st2.RamBytes > 2 * 1024 * 1024, "RAM buffer (audio + video) must occupy memory");
        Check(st2.CurrentClipElapsedFrames <= 5 * Sr + Sr * 0.5, "buffer must not significantly exceed the configured clip length");
        Check(st2.VideoTrackCount == 1, "video track must be running");
        Check(!Directory.GetFiles(lib.ClipsDir, "*.mkv").Any(), "no MKV may exist on disk during the replay buffer");

        // Clip-Sound-Stummschaltung (wie beim F9 im Host) – darf die laufende Aufnahme nicht stören.
        engine.SuppressPcCapture(0.5);

        bool requested = engine.SaveReplayClipNow();
        Check(requested, "F9/SaveReplayClipNow must request a clip");
        var res = await waiter.NextAsync(40, "Replay");
        Console.WriteLine($"       Clip: {Path.GetFileName(res.MkvPath)} | {res.DurationSeconds:0.00}s | {res.SizeBytes / 1048576.0:0.0} MB | Video {res.VideoTrackCount} | Audio {res.AudioTrackCount} | title '{res.Title}' | monitors '{res.Monitors}'");

        Check(File.Exists(res.MkvPath), "master MKV must exist");
        Equal(lib.ClipsDir, Path.GetDirectoryName(res.MkvPath), "MKV must be directly inside the clips folder");
        Equal("replay", res.Mode, "mode");
        Equal("clipstudio", res.Source, "source");
        Equal(1, res.VideoTrackCount, "video tracks");
        Equal(5, res.AudioTrackCount, "audio tracks (Mix, Microphone, Discord, Spotify, PC)");
        Check(res.DurationSeconds >= 4.5 && res.DurationSeconds <= 9.5, $"clip duration plausible (5s + up to 1 GOP): {res.DurationSeconds:0.00}s");
        Equal(new FileInfo(res.MkvPath).Length, res.SizeBytes, "size");
        Check(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(res.MkvPath), @"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}_.+_[0-9a-z]{4,8}\.mkv$"),
            "file name follows schema YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv: " + Path.GetFileName(res.MkvPath));
        Check(!string.IsNullOrWhiteSpace(res.Monitors), "monitors in result");
        string expectedTitle = ClipNaming.BuildMonitorTitle(res.Monitors.Split(';', StringSplitOptions.TrimEntries));
        Equal(expectedTitle, res.Title, "auto title = source monitors");

        // Aufnahme läuft weiter (Puffer wurde nicht gestoppt)
        Check(engine.GetLiveStatus().IsRunning, "replay must continue after F9");
        await Task.Delay(1200);
        Check(engine.GetLiveStatus().RecordedFrames > st2.RecordedFrames + 0.7 * Sr, "timeline continues after F9");
        await engine.StopAsync();
        Check(!engine.GetLiveStatus().IsRunning, "engine must be stopped after StopAsync");

        // Arbeitsordner der Session muss nach Stop aufgeräumt sein
        Check(Directory.Exists(AppPaths.WorkRoot) && Directory.GetDirectories(AppPaths.WorkRoot).Length == 0, "cache\\work must be empty after stop");
        Check(Directory.GetFiles(lib.ClipsDir).Length == 1, "exactly one master MKV in the clips folder (no sidecars/subfolders)");
        Equal(0, Directory.GetDirectories(lib.ClipsDir).Length, "flat library without subfolders");

        // ffprobe direkt: Streams, Codecs, Tags
        var probe = await MkvProbe.ProbeAsync(_ffprobe, res.MkvPath);
        Check(probe != null, "ffprobe must be able to read the MKV");
        Equal(res.Id, probe!.Id, "CLIPSTUDIO_ID");
        Equal(res.Title, probe.Title, "title tag");
        Equal("replay", probe.Mode, "CLIPSTUDIO_MODE");
        Equal("clipstudio", probe.Source, "CLIPSTUDIO_SOURCE");
        Equal(res.Monitors, probe.Monitors, "CLIPSTUDIO_MONITORS");
        Equal(1, probe.VideoTracks, "Video-Streams");
        Equal(5, probe.AudioTracks, "Audio-Streams");
        Equal("hevc", probe.VideoCodec, "video codec (HEVC auto/AMF)");
        Equal("opus", probe.AudioCodec, "audio codec (Opus)");
        Equal("Main Monitor", probe.GetVideoTitleList().Single(), "video title");
        Equal("Mix,Microphone,Discord,Spotify,PC Audio", string.Join(",", probe.GetAudioTitleList()), "audio track titles");
        Check(Math.Abs(probe.Fps - 60) < 0.6, "60 fps expected: " + probe.Fps);
        Check(probe.Width >= 1280 && probe.Height >= 720, $"resolution: {probe.Width}×{probe.Height}");
        var rawTags = JsonDocument.Parse(probe.ExtraJson).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
        Check(rawTags.TryGetValue("CLIPSTUDIO_SCHEMA", out var schemaTag) && schemaTag == "1", "CLIPSTUDIO_SCHEMA=1 tag missing: " + string.Join(",", rawTags.Keys.Take(20)));
        Check(rawTags.ContainsKey("CLIPSTUDIO_DURATION"), "CLIPSTUDIO_DURATION tag missing");
        Check(rawTags.ContainsKey("RECORDED_AT"), "RECORDED_AT tag missing");
        Check(rawTags.TryGetValue("CLIPSTUDIO_ENCODER", out var encTag) && encTag.Length > 0 && encTag != "none", "CLIPSTUDIO_ENCODER tag missing");
        Check(rawTags.TryGetValue("CLIPSTUDIO_VIDEO", out var vTag) && System.Text.RegularExpressions.Regex.IsMatch(vTag, @"^\S+ \d+x\d+@60$"), "CLIPSTUDIO_VIDEO tag: " + vTag);
        Check(rawTags.TryGetValue("CLIPSTUDIO_AUDIO", out var aTag) && aTag == "opus", "CLIPSTUDIO_AUDIO tag: " + aTag);
        Check(rawTags.TryGetValue("CLIPSTUDIO_AUDIO_TRACKS", out var atTag) && atTag == "5", "CLIPSTUDIO_AUDIO_TRACKS tag: " + atTag);
        Check(rawTags.ContainsKey("CLIPSTUDIO_VIDEO_BITRATE"), "CLIPSTUDIO_VIDEO_BITRATE tag missing");
        Check(rawTags.TryGetValue("RECORDED_AT_LOCAL", out var recLocal) && recLocal.Length > 10, "RECORDED_AT_LOCAL tag missing");
        Equal(res.StartedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            probe.RecordedAtUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), "RECORDED_AT matches StartedAt");

        // library.db: Sync findet die MKV, Eintrag kommt aus den Tags
        var sync = await lib.SyncAsync();
        Equal(1, sync.TotalFiles, "sync files");
        Equal(1, sync.Probed, "sync newly read");
        Equal(0, sync.Errors, "sync errors");
        var listed = lib.GetAll();
        Equal(1, listed.Count, "library entries");
        var c = listed[0];
        Equal(res.Id, c.Id, "library ID");
        Equal(res.Title, c.Title, "library title");
        Equal("replay", c.Mode, "library mode");
        Equal(1, c.VideoTracks, "library video tracks");
        Equal(5, c.AudioTracks, "library audio tracks");
        Equal("hevc", c.VideoCodec, "video codec");
        Equal(Path.Combine(lib.ClipsDir, c.FileName), c.FilePath, "FilePath");
        Check(c.ResolutionLabel.Contains("60 fps"), "ResolutionLabel: " + c.ResolutionLabel);

        // Zweiter Sync: unverändert → kein erneutes ffprobe
        var sync2 = await lib.SyncAsync();
        Equal(1, sync2.Unchanged, "unchanged file");
        Equal(0, sync2.Probed, "no re-probing");

        _mainClipId = res.Id;
        _mainClipPath = res.MkvPath;
        _mainClipMonitors = res.Monitors;
    }

    private static async Task TestLibraryRebuildAndRename()
    {
        Check(!string.IsNullOrEmpty(_mainClipId), "replay test must run first");
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        string db = lib.LibraryDbPath;
        lib = null!;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SqliteConnectionPoolShim();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(db + suffix)) File.Delete(db + suffix);

        // 1) library.db gelöscht → Neuaufbau ausschließlich aus der MKV
        var fresh = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        Equal(0, fresh.GetAll().Count, "after deleting library.db the library is empty");
        var rebuilt = await fresh.RebuildAsync();
        Equal(1, rebuilt.Probed, "rebuild reads the MKV");
        var clip = fresh.GetAll().Single();
        Equal(_mainClipId, clip.Id, "ID after rebuild (from MKV tag)");
        Equal("Main Monitor", clip.Title, "title after rebuild");
        Equal(_mainClipMonitors, clip.Monitors, "monitors after rebuild");
        Equal("replay", clip.Mode, "mode after rebuild");
        Equal(1, clip.VideoTracks, "video tracks after rebuild");
        Equal(5, clip.AudioTracks, "audio tracks after rebuild");
        Equal("Mix,Microphone,Discord,Spotify,PC Audio", string.Join(",", clip.GetAudioTitleList()), "audio titles after rebuild");
        Equal(DateTimeOffset.UtcNow.Year, clip.RecordedAtLocal.Year, "recording time from tag");

        // 2) Datei frei umbenennen/verschieben → Sync findet sie über die ID wieder
        string oldPath = Path.Combine(fresh.ClipsDir, clip.FileName);
        string movedName = "frei_umbenannt.mkv";
        string movedPath = Path.Combine(fresh.ClipsDir, movedName);
        File.Move(oldPath, movedPath);
        var syncMoved = await fresh.SyncAsync();
        Equal(1, syncMoved.Probed, "renamed file is re-probed");
        Equal(0, syncMoved.Removed, "rename is updated in place (nothing is lost)");
        Equal(1, fresh.GetAll().Count, "no duplicate after rename");
        var moved = fresh.GetAll().Single();
        Equal(_mainClipId, moved.Id, "ID survives a manual rename");
        Equal(movedName, moved.FileName, "new file name");
        Equal("Main Monitor", moved.Title, "title stays");

        // 3) Externe MKV ohne CLIPSTUDIO_ID → Fallback-ID, Quelle "external"
        string extPath = Path.Combine(fresh.ClipsDir, "External Clip.mkv");
        await RunFfmpegAsync(new[]
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
            "-f", "lavfi", "-i", "testsrc=size=320x180:rate=30",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "96k", "-f", "matroska", extPath
        }, "create test MKV");
        var ext = await fresh.ProbeFileAsync(extPath);
        Check(ext != null, "external MKV must be readable");
        Check(ext!.Id.StartsWith("ext-"), "fallback ID for external MKV: " + ext.Id);
        Equal("external", ext.Source, "source external");
        Equal("External Clip", ext.Title, "title from file name");
        Equal("external", ext.Mode, "mode external");
        Equal(1, ext.VideoTracks, "external MKV video tracks");
        Equal(1, ext.AudioTracks, "external MKV audio tracks");

        // 4) Titel ändern: Tag + Dateiname, ID bleibt
        var renamed = await fresh.RetagAndRenameAsync(moved, "My new title");
        Equal(_mainClipId, renamed.Id, "ID survives renaming");
        Equal("My new title", renamed.Title, "new title");
        Check(renamed.FileName.Contains("My_new_title"), "new file name contains the title: " + renamed.FileName);
        Check(renamed.FileName.StartsWith(renamed.RecordedAtLocal.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)), "new file name starts with timestamp");
        Check(File.Exists(renamed.FilePath), "new file exists");
        Check(!File.Exists(movedPath), "old file was renamed");
        Equal(2, fresh.GetAll().Count, "library still contains 2 clips (no duplicate)");
        var reparsed = await MkvProbe.ProbeAsync(_ffprobe, renamed.FilePath);
        Equal("My new title", reparsed!.Title, "title tag inside the MKV updated");
        Check(reparsed.GetAudioTitleList().SequenceEqual(["Mix", "Microphone", "Discord", "Spotify", "PC Audio"]), "tracks survive the retag");
        Check(reparsed.DurationSeconds > 4.5, "duration survives the retag");

        _mainClipPath = renamed.FilePath;
    }

    private static async Task TestClipTrimAndUnicodeNames()
    {
        // Robust file name conversion with emojis / special characters / reserved names
        string emojiTitle = "🔥 Ace of Spades – 1v3 🎯";
        string safe = ClipNaming.SanitizeTitle(emojiTitle);
        Check(safe.Contains("🔥") && safe.Contains("🎯") && safe.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "emojis survive filename sanitizing: " + safe);
        Check(!safe.Contains('\uFFFD'), "no replacement characters in sanitized name");
        string longEmoji = string.Concat(Enumerable.Repeat("🎮", 40));
        string truncated = ClipNaming.SanitizeTitle(longEmoji, 21);
        Check(truncated.Length <= 21, "sanitized title respects max length");
        bool validSurrogates = true;
        for (int i = 0; i < truncated.Length; i++)
        {
            if (char.IsHighSurrogate(truncated[i]))
            {
                if (i + 1 >= truncated.Length || !char.IsLowSurrogate(truncated[i + 1])) { validSurrogates = false; break; }
                i++;
            }
            else if (char.IsLowSurrogate(truncated[i])) { validSurrogates = false; break; }
        }
        Check(validSurrogates, "truncation never splits surrogate pairs");
        Equal("_CON", ClipNaming.SanitizeTitle("CON"), "reserved Windows device name is prefixed");
        Check(!ClipNaming.SanitizeTitle("a\u0000b\tc").Contains('\u0000'), "control characters are removed");

        // Trim a copy of the replay clip: emoji title rename -> trim -> original overwritten in place
        string trimData = Path.Combine(_testRoot, "trim-data");
        string trimClips = Path.Combine(trimData, "clips");
        Directory.CreateDirectory(trimClips);
        string srcPath = Path.Combine(trimClips, "original.mkv");
        File.Copy(_mainClipPath, srcPath, overwrite: true);
        var lib = new LibraryService(trimData, _ffmpeg, _ffprobe);
        await lib.RebuildAsync();
        var clip = lib.GetAll().Single();
        var withEmoji = await lib.RetagAndRenameAsync(clip, emojiTitle);
        Equal(emojiTitle, withEmoji.Title, "emoji title stored in MKV tags");
        Check(withEmoji.FileName.Contains("🔥") && withEmoji.FileName.Contains("🎯"), "emoji title in file name: " + withEmoji.FileName);
        withEmoji = await lib.UpdateClipMetadataAsync(withEmoji, "  Clips\nTest ", "clutch, #friends, clutch ; ranked ", hidden: true);
        Equal("Clips Test", withEmoji.Category, "category normalized and saved to MKV tag");
        Equal("clutch, #friends, ranked", withEmoji.Tags, "tags normalized, deduplicated and saved");
        Check(withEmoji.Hidden, "hidden flag saved to MKV tag");
        Equal(1, new LibraryQuery { HiddenMode = "hidden", Category = "clips test", Tag = "ranked" }.Apply([withEmoji]).Count, "hidden/category/tag filters match");
        Equal(0, new LibraryQuery().Apply([withEmoji]).Count, "hidden clips are excluded from the default visible query");
        double originalDuration = withEmoji.DurationSeconds;
        long originalSize = new FileInfo(withEmoji.FilePath).Length;

        // Full range is rejected and leaves the file untouched
        bool rejected = false;
        try { await lib.TrimAsync(withEmoji, 0, originalDuration); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "trimming the whole clip is rejected");
        Equal(originalSize, new FileInfo(withEmoji.FilePath).Length, "rejected trim leaves the original untouched");

        // Real trim: keep 1.2s .. 3.4s (~2.2s), overwrite original file
        var trimmed = await lib.TrimAsync(withEmoji, 1.2, 3.4);
        Check(trimmed.DurationSeconds >= 1.5 && trimmed.DurationSeconds <= 3.2, $"trimmed duration ~2.2s (got {trimmed.DurationSeconds:0.00}s)");
        Equal(withEmoji.FileName, trimmed.FileName, "original file name is kept (file overwritten in place)");
        Check(File.Exists(trimmed.FilePath), "trimmed file exists at the original path");
        Check(new FileInfo(trimmed.FilePath).Length != originalSize, "original file was overwritten with the trimmed content");
        Equal(emojiTitle, trimmed.Title, "emoji title survives trimming");
        Equal(withEmoji.Id, trimmed.Id, "clip ID survives trimming");
        Equal(withEmoji.VideoTracks, trimmed.VideoTracks, "video tracks survive trimming");
        Equal(withEmoji.AudioTracks, trimmed.AudioTracks, "all audio tracks survive trimming");
        Equal("Clips Test", trimmed.Category, "category survives trimming");
        Equal("clutch, #friends, ranked", trimmed.Tags, "tags survive trimming");
        Check(trimmed.Hidden, "hidden flag survives trimming");
        Check(string.IsNullOrEmpty(trimmed.Sha256), "trim clears the cloud verification SHA-256");
        Check(Directory.GetFiles(trimClips, "*trim.tmp*").Length == 0, "no temp files left after trimming");
        var again = lib.GetAll().Single();
        Check(Math.Abs(again.DurationSeconds - trimmed.DurationSeconds) < 0.2, "library index updated to the trimmed duration");
        Equal("Clips Test", again.Category, "category persisted in library.db");
        Check(again.Hidden, "hidden flag persisted in library.db");
        Check(string.IsNullOrEmpty(again.Sha256), "SHA stays cleared in library.db after trim");
        Console.WriteLine($"       trimmed '{trimmed.Title}': {originalDuration:0.00}s -> {trimmed.DurationSeconds:0.00}s, {originalSize / 1024} KB -> {trimmed.SizeBytes / 1024} KB, {trimmed.VideoTracks} video / {trimmed.AudioTracks} audio tracks");
    }

    private static void SqliteConnectionPoolShim()
    {
        try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { /* egal */ }
    }

    private static async Task TestExport()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        var clip = lib.GetById(_mainClipId) ?? throw new TestFailure("main clip missing from library");
        clip.FilePath = Path.Combine(lib.ClipsDir, clip.FileName);
        string hashBefore = Sha256(clip.FilePath);
        var fiBefore = new FileInfo(clip.FilePath);
        long sizeBefore = fiBefore.Length;
        int clipCountBefore = Directory.GetFiles(lib.ClipsDir, "*.mkv").Length;
        string outDir = Path.Combine(_testRoot, "export");
        Directory.CreateDirectory(outDir);

        var titles = clip.GetAudioTitleList();
        Equal("Mix,Microphone,Discord,Spotify,PC Audio", string.Join(",", titles), "audio titles in master");
        var tracks = new List<ExportAudioTrack>
        {
            new() { StreamIndex = 1, Title = "Microphone", Enabled = false, Gain = 0 },
            new() { StreamIndex = 2, Title = "Discord", Enabled = true, Gain = 1.0 },
            new() { StreamIndex = 3, Title = "PC Audio", Enabled = true, Gain = 0.8 }
        };

        // MP4: Video-Copy + AAC, eine Videospur
        string mp4 = await ExportService.ExportAsync(_ffmpeg, clip.FilePath, clip.Title, clip.RecordedAtLocal, clip.Id,
            new ExportOptions { OutputDirectory = outDir, Format = ExportFormat.Mp4, VideoTrackIndex = 0, AllVideoTracks = false, AudioTracks = tracks, AudioBitrateKbps = 192 });
        Check(File.Exists(mp4), "MP4 export exists");
        Equal(".mp4", Path.GetExtension(mp4), "MP4 extension");
        var mp4Streams = await ProbeStreamsAsync(mp4);
        Equal(1, mp4Streams.Count(s => s.Type == "video"), "MP4: exactly one video track");
        Equal("hevc", mp4Streams.First(s => s.Type == "video").Codec, "MP4: video is copied (HEVC)");
        Equal(1, mp4Streams.Count(s => s.Type == "audio"), "MP4: exactly one audio track");
        Equal("aac", mp4Streams.First(s => s.Type == "audio").Codec, "MP4: AAC audio");
        Check(new FileInfo(mp4).Length > 100_000, "MP4 size plausible: " + new FileInfo(mp4).Length);
        Console.WriteLine($"       MP4: {Path.GetFileName(mp4)} ({new FileInfo(mp4).Length / 1048576.0:0.0} MB)");

        // MKV: Video-Copy (alle Videospuren) + Opus
        string mkv = await ExportService.ExportAsync(_ffmpeg, clip.FilePath, clip.Title, clip.RecordedAtLocal, clip.Id,
            new ExportOptions { OutputDirectory = outDir, Format = ExportFormat.Mkv, VideoTrackIndex = 0, AllVideoTracks = true, AudioTracks = tracks, AudioBitrateKbps = 128 });
        Check(File.Exists(mkv), "MKV export exists");
        Equal(".mkv", Path.GetExtension(mkv), "MKV extension");
        var mkvStreams = await ProbeStreamsAsync(mkv);
        Equal(1, mkvStreams.Count(s => s.Type == "video"), "MKV export: one video track (source has one)");
        Equal("hevc", mkvStreams.First(s => s.Type == "video").Codec, "MKV export: video copy");
        Equal("opus", mkvStreams.First(s => s.Type == "audio").Codec, "MKV export: Opus audio");
        Check(new FileInfo(mkv).Length > 100_000, "MKV size plausible");

        // Export mit nur einer deaktivierten Spur → Fehler, kein kaputter Export
        bool failed = false;
        try
        {
            await ExportService.ExportAsync(_ffmpeg, clip.FilePath, clip.Title, clip.RecordedAtLocal, clip.Id,
                new ExportOptions { OutputDirectory = outDir, Format = ExportFormat.Mp4, AudioTracks = [new ExportAudioTrack { StreamIndex = 1, Title = "Microphone", Enabled = false, Gain = 0 }] });
        }
        catch { failed = true; }
        Check(failed, "export without an active audio track must fail");

        // Master bleibt unangetastet
        Equal(hashBefore, Sha256(clip.FilePath), "master MKV unchanged (hash)");
        Equal(sizeBefore, new FileInfo(clip.FilePath).Length, "master MKV unchanged (size)");
        Equal(clipCountBefore, Directory.GetFiles(lib.ClipsDir, "*.mkv").Length, "export does not place a file in the library");
        Equal(2, Directory.GetFiles(outDir).Length, "exactly two export files in the destination folder");
        var names = lib.GetAll().Select(c => c.FileName).OrderBy(n => n).ToArray();
        Check(names.Length == 2, "library unchanged (2 clips)");
    }

    private static async Task TestContinuous()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        await lib.SyncAsync(); // Bibliothek auf Stand der vorhandenen MKVs bringen
        int before = lib.GetAll().Count;
        long ramAtStart;
        await using var engine = new AudioEngine();
        var waiter = new ClipWaiter();
        engine.ClipFinalized += waiter.OnClip;
        engine.ClipFailed += waiter.OnError;

        var cap = new CaptureOptions { MicEnabled = false, DiscordEnabled = true, PcEnabled = true, ClipLengthFrames = 3600L * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = lib.ClipsDir, FfmpegPath = _ffmpeg, FfprobePath = _ffprobe, AudioCodec = AudioCodecKind.Opus, AudioBitrateKbps = 128 };
        var vset = new VideoSettings { Enabled = false, ClipLengthSeconds = 3600 };
        await engine.StartAsync(cap, outOpt, vset, CaptureMode.Continuous);
        var st = engine.GetLiveStatus();
        Check(st.IsRunning && st.IsContinuous, "continuous recording must be running");
        Equal(0, st.VideoTrackCount, "video off");
        await Task.Delay(4300);
        var st2 = engine.GetLiveStatus();
        Check(st2.RecordedFrames > 3.8 * Sr, "continuous recording captures: " + st2.RecordedFrames / Sr);
        ramAtStart = st2.RamBytes;
        Check(ramAtStart < 50L * 1024 * 1024, $"continuous recording must not buffer audio in RAM (RAM {ramAtStart / 1048576.0:0.0} MB)");
        Check(!engine.SaveReplayClipNow(), "F9/SaveReplayClipNow is disabled during continuous recording");
        Check(!Directory.GetFiles(lib.ClipsDir, "*.mkv").Any(f => f.Contains("_Audio_")), "no intermediate MKV is created during continuous recording");

        await engine.StopAsync();
        // StopAsync wartet auf die Finalisierung → Event ist bereits ausgelöst
        Check(waiter.TryTake(out var res), "continuous recording must deliver exactly one clip on stop");
        Check(res != null, "clip result present");
        Console.WriteLine($"       continuous clip: {Path.GetFileName(res!.MkvPath)} | {res.DurationSeconds:0.00}s | audio {res.AudioTrackCount} | mode {res.Mode}");
        Equal("continuous", res.Mode, "continuous recording mode");
        Equal("Audio", res.Title, "title without video");
        Equal(0, res.VideoTrackCount, "no video track");
        Equal(5, res.AudioTrackCount, "five audio tracks");
        Check(res.DurationSeconds >= 3.5 && res.DurationSeconds <= 6.5, "duration matches recording time: " + res.DurationSeconds);
        Check(!waiter.TryTake(out _), "exactly one clip per session");
        Equal(0, Directory.GetDirectories(AppPaths.WorkRoot).Length, "work folder cleaned up after continuous recording");
        Check(Directory.Exists(Path.GetDirectoryName(res.MkvPath)) && res.MkvPath.StartsWith(lib.ClipsDir, StringComparison.OrdinalIgnoreCase), "MKV is inside the clips folder");

        var probe = await MkvProbe.ProbeAsync(_ffprobe, res.MkvPath);
        Equal("continuous", probe!.Mode, "CLIPSTUDIO_MODE=continuous");
        Equal(5, probe.AudioTracks, "Audio-Streams");
        Equal("Mix,Microphone,Discord,Spotify,PC Audio", string.Join(",", probe.GetAudioTitleList()), "audio track titles");
        var sync = await lib.SyncAsync();
        Equal(before + 1, lib.GetAll().Count, "continuous clip in the library");
        Check(sync.Probed >= 1, "new MKV is probed");
    }

    private static LibraryClip MakeClip(string id, string title, string monitors, string source, string mode, int videoTracks, int audioTracks,
        DateTimeOffset recorded, long sizeBytes, double durationSeconds, int height = 1080)
    {
        return new LibraryClip
        {
            Id = id, FileName = id + ".mkv", FilePath = Path.Combine(_dataDir, "clips", id + ".mkv"), Title = title,
            Monitors = monitors, Source = source, Mode = mode, VideoTracks = videoTracks, AudioTracks = audioTracks,
            RecordedAtUtc = recorded.ToUniversalTime(), RecordedOffsetMinutes = (int)recorded.Offset.TotalMinutes,
            SizeBytes = sizeBytes, DurationSeconds = durationSeconds, Height = height, Width = height > 0 ? height * 16 / 9 : 0, Fps = 60
        };
    }

    private static Task TestTitlesAndQuery()
    {
        // Automatische Titel gelten als unbeschriftet ("Untitled")
        Check(ClipTitles.IsUntitled("Main Monitor", "Main Monitor"), "auto title single monitor is untitled");
        Check(ClipTitles.IsUntitled("Main Monitor + Monitor 2", "Main Monitor; Monitor 2"), "auto title two monitors is untitled");
        Check(ClipTitles.IsUntitled("Audio", ""), "audio-only auto title is untitled");
        Check(ClipTitles.IsUntitled("", null), "empty title is untitled");
        Check(ClipTitles.IsUntitled("Untitled", "Main Monitor"), "literal Untitled is untitled");
        Check(!ClipTitles.IsUntitled("Valorant ranked", "Main Monitor"), "real title is named");
        Check(!ClipTitles.IsUntitled("Monitor 2 + Main Monitor", "Main Monitor; Monitor 2"), "non-canonical order is not the auto title");
        Equal("Untitled", ClipTitles.DisplayTitle("Main Monitor", "Main Monitor"), "display title for auto title");
        Equal("Valorant ranked", ClipTitles.DisplayTitle("Valorant ranked", "Main Monitor"), "display title for named clip");
        var autoClip = new LibraryClip { Title = "Main Monitor", Monitors = "Main Monitor" };
        Equal("Untitled", ClipTitles.DisplayTitle(autoClip), "DisplayTitle(clip) for auto title");
        Equal("Main Monitor", ClipTitles.AutoTitle("Main Monitor"), "AutoTitle single");
        Equal("Main Monitor + Monitor 2", ClipTitles.AutoTitle("Monitor 2; Main Monitor"), "AutoTitle sorted");
        Equal("Audio", ClipTitles.AutoTitle(""), "AutoTitle without monitors");

        var today = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.FromHours(1));
        var c1 = MakeClip("a1", "Main Monitor", "Main Monitor", "clipstudio", "replay", 1, 4, today, 200_000_000, 420, 1080);
        var c2 = MakeClip("a2", "Valorant Ranked", "", "medal", "import", 1, 1, today.AddDays(-1), 50_000_000, 30, 720);
        var c3 = MakeClip("a3", "Holiday trip", "Main Monitor; Monitor 2", "external", "external", 2, 1, today.AddDays(-2), 80_000_000, 600, 1080);
        var c4 = MakeClip("a4", "Audio", "", "clipstudio", "continuous", 0, 4, today.AddHours(-1), 10_000_000, 3600, 0);
        var all = new List<LibraryClip> { c1, c2, c3, c4 };

        List<LibraryClip> Q(Action<LibraryQuery> cfg) { var q = new LibraryQuery(); cfg(q); return q.Apply(all); }

        Equal("a1,a4,a2,a3", string.Join(",", Q(q => { }).Select(c => c.Id)), "newest first (default)");
        Equal("a3,a2,a4,a1", string.Join(",", Q(q => q.Sort = "oldest").Select(c => c.Id)), "oldest first");
        Equal("a1,a4", string.Join(",", Q(q => q.TitleKind = "untitled").Select(c => c.Id)), "untitled filter");
        Equal("a2,a3", string.Join(",", Q(q => q.TitleKind = "named").Select(c => c.Id)), "named filter (sorted newest first)");
        Equal("a2", string.Join(",", Q(q => q.Source = "medal").Select(c => c.Id)), "source filter medal");
        Equal("a1,a4", string.Join(",", Q(q => q.Source = "clipstudio").Select(c => c.Id)), "source filter clipstudio");
        Equal("a3", string.Join(",", Q(q => q.Source = "external").Select(c => c.Id)), "source filter external");
        Equal("a1,a3", string.Join(",", Q(q => q.Monitor = "Main Monitor").Select(c => c.Id)), "monitor filter Main Monitor");
        Equal("a3", string.Join(",", Q(q => q.Monitor = "Monitor 2").Select(c => c.Id)), "monitor filter Monitor 2");
        Equal("a4", string.Join(",", Q(q => q.Monitor = "none").Select(c => c.Id)), "audio-only filter");
        Equal("a1,a4", string.Join(",", Q(q => q.Text = "untitled").Select(c => c.Id)), "search 'untitled'");
        Equal("a2", string.Join(",", Q(q => q.Text = "valorant").Select(c => c.Id)), "search title");
        Equal("a3", string.Join(",", Q(q => q.Text = "holiday main").Select(c => c.Id)), "search multiple terms (AND)");
        Equal("a2", string.Join(",", Q(q => q.Text = "medal").Select(c => c.Id)), "search source label");
        Equal("a4", string.Join(",", Q(q => q.Text = "continuous").Select(c => c.Id)), "search mode label");
        Equal("a2", string.Join(",", Q(q => q.Text = "1280").Select(c => c.Id)), "search resolution");
        Equal("a1", string.Join(",", Q(q => { q.TitleKind = "untitled"; q.Monitor = "Main Monitor"; }).Select(c => c.Id)), "combined filters");
        Equal("a1,a3,a2,a4", string.Join(",", Q(q => q.Sort = "largest").Select(c => c.Id)), "largest first");
        Equal("a4,a3,a1,a2", string.Join(",", Q(q => q.Sort = "longest").Select(c => c.Id)), "longest first");
        Equal("a3,a1,a4,a2", string.Join(",", Q(q => q.Sort = "title").Select(c => c.Id)), "title A-Z (Untitled sorted as U)");
        Equal(0, Q(q => q.Text = "gibtesnicht").Count, "no matches");
        return Task.CompletedTask;
    }

    private static async Task TestThumbnailsAndMediaCommands()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        var clips = lib.GetAll();
        var videoClip = clips.FirstOrDefault(c => c.Id == _mainClipId) ?? throw new TestFailure("main clip missing");
        var audioClip = clips.FirstOrDefault(c => c.Mode == "continuous") ?? throw new TestFailure("continuous clip missing");
        Equal(0, audioClip.VideoTracks, "continuous clip has no video");

        // Thumbnail aus der MKV
        string? thumb = await ThumbnailService.EnsureAsync(videoClip, _dataDir, _ffmpeg);
        Check(thumb != null && File.Exists(thumb), "thumbnail generated: " + thumb);
        long len = new FileInfo(thumb!).Length;
        Check(len > 1500, "thumbnail has plausible size: " + len);
        var head = File.ReadAllBytes(thumb!).Take(2).ToArray();
        Check(head[0] == 0xFF && head[1] == 0xD8, "thumbnail is a JPEG");
        Check(thumb!.StartsWith(ThumbnailService.ThumbsDir(_dataDir), StringComparison.OrdinalIgnoreCase), "thumbnail lives in cache\\thumbs");
        string? again = await ThumbnailService.EnsureAsync(videoClip, _dataDir, _ffmpeg);
        Equal(thumb, again, "cached thumbnail is reused");
        Check(await ThumbnailService.EnsureAsync(audioClip, _dataDir, _ffmpeg) == null, "audio-only clip has no thumbnail");
        Console.WriteLine($"       thumbnail: {Path.GetFileName(thumb)} ({len} bytes)");

        // MediaCommands: Vorschau-Video (rohe BGRA-Frames) – stumm, nur stdout lesen
        int w = 320, h = 180;
        var vArgs = MediaCommands.PreviewVideoArgs(videoClip.FilePath, 0, w, h, 0.0, 24);
        var psi = new ProcessStartInfo(_ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in vArgs) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!)
        {
            var buf = new byte[w * h * 4];
            int got = 0;
            var swRead = Stopwatch.StartNew();
            while (got < buf.Length && swRead.ElapsedMilliseconds < 8000)
            {
                int n = await p.StandardOutput.BaseStream.ReadAsync(buf.AsMemory(got, buf.Length - got));
                if (n <= 0) break;
                got += n;
            }
            Check(got == buf.Length, $"preview video frame readable ({w}x{h} BGRA): {got}/{buf.Length} bytes");
            int nonzero = buf.Count(b => b != 0);
            Check(nonzero > buf.Length / 10, "preview frame contains image data: " + nonzero);
            try { p.Kill(true); } catch { /* ignore */ }
            Console.WriteLine($"       preview frame: {buf.Length} bytes, non-zero {nonzero}");
        }

        // MediaCommands: Audio-Mix (3 Stems) – nur stdout lesen, nichts wird abgespielt
        var stems = new List<AudioMixStem> { new(1, 1.0, true), new(2, 0.8, true), new(3, 0.5, true) };
        var aArgs = MediaCommands.AudioMixArgs(videoClip.FilePath, stems, 0.0);
        string joined = string.Join(" ", aArgs);
        Check(joined.Contains("amix=inputs=3:normalize=0") && joined.Contains("[0:a:1]volume=1") && joined.Contains("[0:a:2]volume=0.8") && joined.Contains("[0:a:3]volume=0.5"),
            "audio mix filter graph: " + joined);
        Check(joined.Contains("-f s16le") && joined.Contains("-ar 48000") && joined.Contains("-ac 2"), "PCM output format");
        var one = MediaCommands.AudioMixArgs(videoClip.FilePath, [new AudioMixStem(0, 0.5, true), new AudioMixStem(1, 1.0, false)], 0.0);
        Check(!string.Join(" ", one).Contains("amix") && string.Join(" ", one).Contains("[0:a:0]volume=0.5"), "single active stem has no amix");
        bool threw = false;
        try { MediaCommands.AudioMixArgs(videoClip.FilePath, [new AudioMixStem(0, 1.0, false)], 0.0); } catch (ArgumentException) { threw = true; }
        Check(threw, "no active stem must throw");

        var psi2 = new ProcessStartInfo(_ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in aArgs) psi2.ArgumentList.Add(a);
        using (var p = Process.Start(psi2)!)
        {
            var buf = new byte[19200]; // 0,2 s
            int got = 0;
            var sw = Stopwatch.StartNew();
            while (got < buf.Length && sw.ElapsedMilliseconds < 8000)
            {
                int n = await p.StandardOutput.BaseStream.ReadAsync(buf.AsMemory(got, buf.Length - got));
                if (n <= 0) break;
                got += n;
            }
            Check(got == buf.Length, $"mixed PCM readable ({got}/{buf.Length} bytes)");
            try { p.Kill(true); } catch { /* ignore */ }
            Console.WriteLine($"       audio mix PCM: {got} bytes (0.2 s s16le stereo) decoded");
        }
    }

    private static Task TestTimeText()
    {
        void Ok(string text, double expected)
        {
            Check(TimeText.TryParse(text, out double v), $"parse '{text}'");
            Check(Math.Abs(v - expected) < 0.001, $"parse '{text}': expected {expected}, got {v}");
        }
        Ok("12", 12); Ok("12.5", 12.5); Ok("0,5", 0.5); Ok("0:05", 5); Ok("0:12.5", 12.5); Ok("1:02", 62); Ok("01:02:03.5", 3723.5); Ok(" 0:07 ", 7);
        foreach (var bad in new[] { "", "  ", "abc", "-3", "1:2:3:4", ":", "1:", ":05", "1:2.5:3", "12s" })
            Check(!TimeText.TryParse(bad, out _), $"'{bad}' must be rejected");
        Equal("0:00", TimeText.Format(0), "format 0");
        Equal("0:07", TimeText.Format(7.0), "format 7");
        Equal("0:07.5", TimeText.Format(7.48), "format 7.48");
        Equal("1:02", TimeText.Format(62.0), "format 62");
        Equal("62:03", TimeText.Format(3723), "format 3723");
        return Task.CompletedTask;
    }

    private static async Task<(string Codec, double Duration, long Size)> ProbeAudioAsync(string path)
    {
        var psi = new ProcessStartInfo(_ffprobe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "format=duration:stream=codec_name,codec_type", "-of", "json", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new TestFailure("ffprobe could not be started.");
        string json = await p.StandardOutput.ReadToEndAsync();
        _ = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new TestFailure("ffprobe error for " + path);
        using var doc = JsonDocument.Parse(json);
        string codec = "";
        if (doc.RootElement.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
                if (s.TryGetProperty("codec_type", out var ct) && ct.GetString() == "audio" && s.TryGetProperty("codec_name", out var cn)) { codec = cn.GetString() ?? ""; break; }
        double dur = 0;
        if (doc.RootElement.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var d))
            double.TryParse(d.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out dur);
        return (codec, dur, new FileInfo(path).Length);
    }

    private static async Task TestAudioOnlyExport()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        var clip = lib.GetById(_mainClipId) ?? throw new TestFailure("main clip missing");
        clip.FilePath = Path.Combine(lib.ClipsDir, clip.FileName);
        string hash = Sha256(clip.FilePath);
        string outDir = Path.Combine(_testRoot, "audio-export");
        Directory.CreateDirectory(outDir);
        var tracks = new List<ExportAudioTrack>
        {
            new() { StreamIndex = 1, Title = "Microphone", Enabled = false, Gain = 0 },
            new() { StreamIndex = 2, Title = "Discord", Enabled = true, Gain = 1.0 },
            new() { StreamIndex = 3, Title = "PC Audio", Enabled = true, Gain = 0.8 }
        };

        // Alle Formate (ganzer Clip)
        (AudioExportFormat Format, string Ext, string Codec)[] formats =
        [
            (AudioExportFormat.Wav, ".wav", "pcm_s16le"), (AudioExportFormat.Mp3, ".mp3", "mp3"), (AudioExportFormat.Ogg, ".ogg", "opus"),
            (AudioExportFormat.Flac, ".flac", "flac"), (AudioExportFormat.M4a, ".m4a", "aac")
        ];
        foreach (var f in formats)
        {
            string path = await ExportService.ExportAudioOnlyAsync(_ffmpeg, clip.FilePath, "My new title", clip.Id, new AudioExportOptions { OutputDirectory = outDir, Format = f.Format, AudioTracks = tracks, BitrateKbps = 192 });
            Check(File.Exists(path), $"audio export {f.Format} exists");
            Equal(f.Ext, Path.GetExtension(path), $"{f.Format} extension");
            string fn = Path.GetFileName(path);
            Check(fn.StartsWith("My_new_title_") && fn.Contains(ClipNaming.ShortId(clip.Id)), $"soundboard file name: {fn}");
            var probe = await ProbeAudioAsync(path);
            Equal(f.Codec, probe.Codec, $"{f.Format} codec");
            Check(Math.Abs(probe.Duration - clip.DurationSeconds) < 0.45, $"{f.Format} full duration {probe.Duration:0.00}s vs clip {clip.DurationSeconds:0.00}s");
            Check(probe.Size > 3000, $"{f.Format} size {probe.Size}");
            Console.WriteLine($"       {f.Format,-4} {probe.Size,8} bytes, {probe.Codec}, {probe.Duration:0.00}s → {fn}");
        }

        // Zeitbereich: 1.0 s – 2.5 s (WAV + M4A)
        string wavCut = await ExportService.ExportAudioOnlyAsync(_ffmpeg, clip.FilePath, "My new title", clip.Id, new AudioExportOptions { OutputDirectory = outDir, Format = AudioExportFormat.Wav, AudioTracks = tracks, StartSeconds = 1.0, EndSeconds = 2.5 });
        var cutProbe = await ProbeAudioAsync(wavCut);
        Check(Math.Abs(cutProbe.Duration - 1.5) < 0.12, $"trimmed WAV duration ≈ 1.5s (actual {cutProbe.Duration:0.00}s)");
        string m4aCut = await ExportService.ExportAudioOnlyAsync(_ffmpeg, clip.FilePath, "My new title", clip.Id, new AudioExportOptions { OutputDirectory = outDir, Format = AudioExportFormat.M4a, AudioTracks = tracks, StartSeconds = 1.0, EndSeconds = 2.5 });
        var m4aProbe = await ProbeAudioAsync(m4aCut);
        Check(Math.Abs(m4aProbe.Duration - 1.5) < 0.25, $"trimmed M4A duration ≈ 1.5s (actual {m4aProbe.Duration:0.00}s)");
        // Start bis Ende (ohne EndSeconds) → 1 s
        double start = Math.Max(0, clip.DurationSeconds - 1.0);
        string tail = await ExportService.ExportAudioOnlyAsync(_ffmpeg, clip.FilePath, "My new title", clip.Id, new AudioExportOptions { OutputDirectory = outDir, Format = AudioExportFormat.Wav, AudioTracks = tracks, StartSeconds = start });
        var tailProbe = await ProbeAudioAsync(tail);
        // Der Audiostrom der Master-MKV kann minimal kürzer sein als die Container-Dauer (Video-Tail) → Bereich prüfen.
        Check(tailProbe.Duration > 0.5 && tailProbe.Duration <= 1.15, $"tail WAV duration up to ~1.0s (actual {tailProbe.Duration:0.00}s)");
        Console.WriteLine($"       cut 1.0–2.5 s: WAV {cutProbe.Duration:0.00}s, M4A {m4aProbe.Duration:0.00}s; tail from {start:0.00}s: {tailProbe.Duration:0.00}s");

        // Fehlerfälle
        bool threw = false;
        try { await ExportService.ExportAudioOnlyAsync(_ffmpeg, clip.FilePath, "x", clip.Id, new AudioExportOptions { OutputDirectory = outDir, AudioTracks = tracks, StartSeconds = 1.5, EndSeconds = 1.0 }); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "empty range must throw ArgumentException");
        threw = false;
        try { await ExportService.ExportAudioOnlyAsync(_ffmpeg, clip.FilePath, "x", clip.Id, new AudioExportOptions { OutputDirectory = outDir, AudioTracks = [new ExportAudioTrack { StreamIndex = 1, Enabled = true, Gain = 0 }] }); }
        catch (InvalidOperationException) { threw = true; }
        Check(threw, "no active stem must throw InvalidOperationException");
        Equal(hash, Sha256(clip.FilePath), "master unchanged after audio exports");
    }

    private static async Task TestStorageManagement()
    {
        string src = Path.Combine(_testRoot, "storage-src");
        string dst = Path.Combine(_testRoot, "storage-dst");
        string clipsDir = Path.Combine(src, "clips");
        Directory.CreateDirectory(clipsDir);
        Directory.CreateDirectory(Path.Combine(src, "config"));
        Directory.CreateDirectory(Path.Combine(src, "logs"));
        Directory.CreateDirectory(Path.Combine(src, "cache", "thumbs"));
        Directory.CreateDirectory(Path.Combine(src, "cache", "work"));

        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        var mainClip = lib.GetById(_mainClipId) ?? throw new TestFailure("main clip missing");
        string clipName = "clip_für_storage.mkv"; // absichtlich mit Umlaut
        string clipPath = Path.Combine(clipsDir, clipName);
        File.Copy(Path.Combine(lib.ClipsDir, mainClip.FileName), clipPath);
        File.WriteAllText(Path.Combine(src, "config", "settings.json"), "{\"marker\":\"source\"}");
        File.WriteAllText(Path.Combine(src, "logs", "clipstudio-test.log"), "log line");
        File.WriteAllBytes(Path.Combine(src, "cache", "thumbs", "thumb.jpg"), new byte[4321]);
        File.WriteAllBytes(Path.Combine(src, "cache", "work", "junk.tmp"), new byte[2048]);
        var miniLib = new LibraryService(src, _ffmpeg, _ffprobe);
        var upsert = await miniLib.ProbeFileAsync(clipPath); // schreibt library.db (+ WAL)
        Check(upsert != null, "mini library probed the clip");

        // 1) Statistik
        var st = StorageService.GetStats(src);
        Equal(1, st.ClipCount, "stats clip count");
        Equal(new FileInfo(clipPath).Length, st.ClipsBytes, "stats clips bytes");
        Equal(4321L, st.ThumbsBytes, "stats thumbs bytes");
        Check(st.CacheBytes >= 4321 + 2048, "stats cache bytes");
        Check(st.LogsBytes >= 8, "stats logs bytes");
        Check(st.DbBytes > 0, "stats db bytes");
        Equal(src, st.DataDir, "stats data dir");
        Check(st.DriveReady && st.FreeBytes > 0 && st.DriveTotalBytes > 0, "stats drive info");
        Check(st.TotalBytes == st.ClipsBytes + st.CacheBytes + st.LogsBytes + st.DbBytes, "stats total");

        // 2) Cache leeren
        long freed = StorageService.ClearCache(src);
        Check(freed >= 4321 + 2048, $"cache clear freed {freed}");
        Check(!File.Exists(Path.Combine(src, "cache", "thumbs", "thumb.jpg")), "thumb removed by cache clear");
        Check(!File.Exists(Path.Combine(src, "cache", "work", "junk.tmp")), "work file removed by cache clear");
        Check(File.Exists(clipPath), "clip survives cache clear");
        File.WriteAllBytes(Path.Combine(src, "cache", "thumbs", "thumb.jpg"), new byte[4321]);
        File.WriteAllBytes(Path.Combine(src, "cache", "work", "junk.tmp"), new byte[2048]);

        // 3) Fehlerfälle
        Check(!(await StorageService.MoveDataFolderAsync(src, Path.Combine(src, "sub"))).Success, "target inside source must fail");
        Check(!(await StorageService.MoveDataFolderAsync(src, src)).Success, "same folder must fail");
        Check(!(await StorageService.MoveDataFolderAsync(Path.Combine(_testRoot, "does-not-exist"), dst)).Success, "missing source must fail");

        // 4) Verschieben
        var res = await StorageService.MoveDataFolderAsync(src, dst);
        Check(res.Success, "move succeeded: " + res.Error + " " + string.Join(" | ", res.Errors));
        Check(res.FilesMoved >= 5, "files moved: " + res.FilesMoved);
        Check(res.MovedBytes >= new FileInfo(Path.Combine(dst, "clips", clipName)).Length, "moved bytes");
        Check(!Directory.Exists(src), "source folder removed after move");
        Check(File.Exists(Path.Combine(dst, "clips", clipName)), "clip moved");
        Check(File.Exists(Path.Combine(dst, "config", "settings.json")), "config moved");
        Check(File.Exists(Path.Combine(dst, "logs", "clipstudio-test.log")), "logs moved");
        Check(File.Exists(Path.Combine(dst, "cache", "thumbs", "thumb.jpg")), "cache\\thumbs moved");
        Check(!File.Exists(Path.Combine(dst, "cache", "work", "junk.tmp")), "cache\\work must not be moved");
        Check(File.Exists(Path.Combine(dst, "library.db")), "library.db moved");
        var dstLib = new LibraryService(dst, _ffmpeg, _ffprobe);
        var rebuilt = await dstLib.RebuildAsync();
        Equal(1, rebuilt.TotalFiles, "index rebuilt after move");
        Equal(0, rebuilt.Errors, "rebuild errors after move");
        var movedClip = dstLib.GetAll().Single();
        Equal(mainClip.Id, movedClip.Id, "clip ID after move (from MKV tags)");
        Equal(clipName, movedClip.FileName, "clip file name with umlaut after move");
        Console.WriteLine($"       moved {res.FilesMoved} files ({res.MovedBytes / 1048576.0:0.0} MB); index rebuilt: {rebuilt.TotalFiles} clip(s), id={movedClip.Id}");

        // 5) Ziel enthält bereits Dateien: Konflikte werden zusammengeführt
        string src2 = Path.Combine(_testRoot, "storage-src2"), dst2 = Path.Combine(_testRoot, "storage-dst2");
        Directory.CreateDirectory(Path.Combine(src2, "clips")); Directory.CreateDirectory(Path.Combine(src2, "config"));
        Directory.CreateDirectory(Path.Combine(dst2, "clips")); Directory.CreateDirectory(Path.Combine(dst2, "config"));
        File.WriteAllText(Path.Combine(src2, "clips", "same.mkv"), "SOURCE-CLIP");
        File.WriteAllText(Path.Combine(src2, "clips", "dup.mkv"), "IDENTICAL");
        File.WriteAllText(Path.Combine(src2, "config", "settings.json"), "{\"from\":\"source\"}");
        File.WriteAllText(Path.Combine(dst2, "clips", "same.mkv"), "EXISTING");
        File.WriteAllText(Path.Combine(dst2, "clips", "dup.mkv"), "IDENTICAL");
        File.WriteAllText(Path.Combine(dst2, "config", "settings.json"), "{\"from\":\"old-target\"}");
        var res2 = await StorageService.MoveDataFolderAsync(src2, dst2);
        Check(res2.Success, "merge move succeeded: " + res2.Error);
        string mergedClip = Path.Combine(dst2, "clips", "same_2.mkv");
        Check(File.Exists(mergedClip) && File.ReadAllText(mergedClip) == "SOURCE-CLIP", "conflicting clip moved with unique name");
        Check(File.ReadAllText(Path.Combine(dst2, "clips", "same.mkv")) == "EXISTING", "existing clip untouched");
        Check(!File.Exists(Path.Combine(dst2, "clips", "dup_2.mkv")) && File.ReadAllText(Path.Combine(dst2, "clips", "dup.mkv")) == "IDENTICAL", "identical duplicate not duplicated");
        Equal("{\"from\":\"source\"}", File.ReadAllText(Path.Combine(dst2, "config", "settings.json")), "config overwritten from source");
        Check(!Directory.Exists(src2), "second source folder removed");
    }

    private static async Task TestMedalImport()
    {
        string medalRoot = Environment.GetEnvironmentVariable("CLIPSTUDIO_TEST_MEDAL") is { Length: > 0 } envMedalRoot ? envMedalRoot : @"C:\Medal";
        string clipsDir = Path.Combine(medalRoot, "Clips");
        if (!Directory.Exists(clipsDir)) throw new SkipException(@"C:\Medal\Clips not present – skipping the Medal integration test.");

        string data = Path.Combine(_testRoot, "medaldata");
        var lib = new LibraryService(data, _ffmpeg, _ffprobe);
        var inv = MedalInventoryScanner.Scan(medalRoot, includeClips: true, includeEdits: false, clipsJsonPath: null);
        Check(inv.Entries.Count > 0, "Medal inventory must not be empty");
        Check(inv.Entries.All(e => e.RelativePath.StartsWith("Clips", StringComparison.OrdinalIgnoreCase)), "only Clips\\ entries");
        Console.WriteLine($"       Medal inventory: {inv.Entries.Count} clips, {inv.ClipsBytes / 1073741824.0:0.00} GB, clips.json={(inv.ClipsJsonFound ? "yes" : "no")}");

        var small = inv.Entries.Where(e => e.SizeBytes < 30_000_000).OrderBy(e => e.SizeBytes).ToList();
        if (small.Count < 2) throw new SkipException("too few small Medal clips for the import test.");
        var e0 = small[0];
        var e1 = small[1];
        long e0Size = new FileInfo(e0.FilePath).Length;
        long e1Size = new FileInfo(e1.FilePath).Length;

        // 1) Remux (Original behalten)
        var r1 = await MedalImportService.ImportOneAsync(e0, new MedalImportOptions { Compress = false }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, r1.Status, "remux import: " + r1.Message);
        var c0 = r1.Clip!;
        Equal(e0.SourceId, c0.MedalSourceId ?? "", "MEDAL_SOURCE_ID (remux)");
        Equal("medal", c0.Source, "source medal (remux)");
        Equal("import", c0.Mode, "mode import (remux)");
        Equal(1, c0.VideoTracks, "video tracks (remux)");
        Check(c0.AudioTracks >= 1, "audio tracks (remux)");
        Equal(e0.FileName, c0.OriginalFileName ?? "", "original file name as tag");
        Equal(e0.Title, c0.Title, "title taken from Medal");
        Check(c0.FileName.Contains(ClipNaming.SanitizeTitle(e0.Title)), "file name contains Medal title: " + c0.FileName);
        Check(c0.FilePath.StartsWith(lib.ClipsDir, StringComparison.OrdinalIgnoreCase), "import is inside the clips folder");
        Check(File.Exists(e0.FilePath) && new FileInfo(e0.FilePath).Length == e0Size, "Medal original stays untouched");
        var probed0 = await MkvProbe.ProbeAsync(_ffprobe, c0.FilePath);
        Equal(e0.SourceId, probed0!.MedalSourceId ?? "", "MEDAL_SOURCE_ID in MKV tags");
        Equal("medal", probed0.Source, "CLIPSTUDIO_SOURCE=medal");
        Console.WriteLine($"       remux: {Path.GetFileName(c0.FilePath)} ({c0.SizeBytes / 1048576.0:0.0} MB, original {e0Size / 1048576.0:0.0} MB)");

        // 2) Erneuter Import desselben Clips → übersprungen, kein Duplikat
        var r2 = await MedalImportService.ImportOneAsync(e0, new MedalImportOptions { Compress = true, Codec = VideoCodecKind.H264, Preset = QualityPreset.SpaceSaving }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Skipped, r2.Status, "duplicate import is skipped");
        Equal(1, lib.GetAll().Count(c => c.MedalSourceId == e0.SourceId), "no duplicate in the library");

        // 3) Komprimieren (Software-H.264, 720p, 30 fps – schnell & unabhängig von GPU)
        var sw = Stopwatch.StartNew();
        var r3 = await MedalImportService.ImportOneAsync(e1, new MedalImportOptions
        {
            Compress = true, Codec = VideoCodecKind.H264, EncoderMode = EncoderMode.Software, Preset = QualityPreset.SpaceSaving,
            TargetHeight = 720, FpsMode = 30, AudioBitrateKbps = 128
        }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, r3.Status, "compressed import: " + r3.Message);
        var c1 = r3.Clip!;
        Equal(1280, c1.Width, "width after downscale");
        Equal(720, c1.Height, "height after downscale");
        Check(Math.Abs(c1.Fps - 30) < 0.6, "30 fps after import: " + c1.Fps);
        Equal(e1.SourceId, c1.MedalSourceId ?? "", "MEDAL_SOURCE_ID (compressed)");
        Check(c1.SizeBytes < e1Size, $"compressed clip must be smaller ({c1.SizeBytes / 1048576.0:0.00} MB < {e1Size / 1048576.0:0.00} MB)");
        Check(c1.Encoder.Contains("264") || c1.Encoder.Length > 0, "encoder tag set: " + c1.Encoder);
        Check(File.Exists(e1.FilePath) && new FileInfo(e1.FilePath).Length == e1Size, "second Medal original stays untouched");
        Console.WriteLine($"       compressed in {sw.ElapsedMilliseconds} ms: {c1.SizeBytes / 1048576.0:0.00} MB (was {e1Size / 1048576.0:0.00} MB), {c1.ResolutionLabel}, {c1.Encoder}");

        // 4) Checkup: 2 von N vorhanden, Rest fehlt
        var rep = await MedalImportService.CheckAsync(inv, lib);
        Equal(inv.Entries.Count, rep.Expected, "checkup expects all Medal clips");
        Equal(2, rep.Found, "checkup found");
        Equal(rep.Expected - 2, rep.Missing, "checkup missing");
        Equal(rep.Missing, rep.MissingEntries.Count, "missing entries listed");
        Check(!rep.MissingEntries.Any(m => m.SourceId == e0.SourceId || m.SourceId == e1.SourceId), "imported clips are not reported as missing");

        // 5) Fehlender Clip (Datei gelöscht) wird erkannt und lässt sich nachimportieren
        File.Delete(c0.FilePath);
        var sync = await lib.SyncAsync();
        Check(sync.Removed >= 1, "deleted MKV is removed from the library");
        var rep2 = await MedalImportService.CheckAsync(inv, lib);
        Equal(1, rep2.Found, "checkup after loss");
        Check(rep2.MissingEntries.Any(m => m.SourceId == e0.SourceId), "lost clip appears on the missing list");
        var again = await MedalImportService.ImportOneAsync(e0, new MedalImportOptions { Compress = false }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, again.Status, "re-import of the missing clip: " + again.Message);
        var rep3 = await MedalImportService.CheckAsync(inv, lib);
        Equal(2, rep3.Found, "checkup after re-import");
        Equal(1, lib.GetAll().Count(c => c.MedalSourceId == e0.SourceId), "no duplicate after re-import either");
        Equal(2, Directory.GetFiles(lib.ClipsDir, "*.mkv").Length, "exactly two MKVs in the import folder");
    }

    private static readonly string[] MultiTrackNames = ["Game", "Microphone", "Discord"];

    /// <summary>Erzeugt eine Medal-artige MP4 mit Video + mehreren AAC-Audiospuren (optional mit Titeln).</summary>
    private static async Task MakeMultiTrackMp4Async(string path, bool withTitles, int audioTracks = 3)
    {
        double[] freqs = [440, 660, 880];
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i", "testsrc=size=640x360:rate=30:duration=3" };
        for (int i = 0; i < audioTracks; i++) args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={freqs[i]}:sample_rate=48000:duration=3"]);
        args.AddRange(["-map", "0:v:0"]);
        for (int i = 0; i < audioTracks; i++) args.AddRange(["-map", $"{i + 1}:a:0"]);
        args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "96k"]);
        if (withTitles)
            for (int i = 0; i < audioTracks; i++) args.AddRange([$"-metadata:s:a:{i}", $"title={MultiTrackNames[i]}"]);
        args.AddRange(["-shortest", "-f", "mp4", path]);
        await RunFfmpegAsync(args.ToArray(), "Multi-track test MP4");
    }

    private static async Task TestMedalMultiTrackImport()
    {
        string dir = Path.Combine(_testRoot, "multitrack");
        Directory.CreateDirectory(dir);
        string libDir = Path.Combine(_testRoot, "multitrack-lib");
        var lib = new LibraryService(libDir, _ffmpeg, _ffprobe);

        // 1) Medal-Multi-Track mit Titeln (Game / Microphone / Discord) → Remux (Original behalten)
        string src = Path.Combine(dir, "MedalTVMultiTrack20261225120000123.mp4");
        await MakeMultiTrackMp4Async(src, withTitles: true);
        var entry = new MedalClipEntry
        {
            SourceId = "test-multitrack-1", SourceKind = "clips", FilePath = src, FileName = Path.GetFileName(src),
            RelativePath = @"Clips\MultiTrack\" + Path.GetFileName(src), SizeBytes = new FileInfo(src).Length,
            Title = "Multi Track Test", RecordedAtUtc = DateTime.UtcNow, RecordedOffsetMinutes = 60
        };
        var r1 = await MedalImportService.ImportOneAsync(entry, new MedalImportOptions { Compress = false }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, r1.Status, "multi-track remux: " + r1.Message);
        var c1 = r1.Clip!;
        Equal(3, c1.AudioTracks, "all 3 audio tracks kept (remux)");
        Equal("Game,Microphone,Discord", string.Join(",", c1.GetAudioTitleList()), "audio track names preserved (remux)");
        Equal("aac", c1.AudioCodec, "audio codec kept (copy)");
        Equal(1, c1.VideoTracks, "video tracks (remux)");
        var probed = await MkvProbe.ProbeAsync(_ffprobe, c1.FilePath);
        Equal(3, probed!.AudioTracks, "MKV contains 3 audio streams");
        Equal("Game,Microphone,Discord", string.Join(",", probed.GetAudioTitleList()), "MKV audio stream titles");
        var tags1 = JsonDocument.Parse(probed.ExtraJson).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
        Check(tags1.TryGetValue("CLIPSTUDIO_AUDIO_TRACKS", out var atag) && atag == "3", "CLIPSTUDIO_AUDIO_TRACKS tag = 3 (actual: " + (atag ?? "missing") + ")");
        var stems = MediaCommands.BuildPreviewStems(c1, 0.8);
        Equal("0,1,2", string.Join(",", stems.Select(s => s.StreamIndex)), "preview mixes all tracks when there is no Mix track");
        // Der Mix über alle 3 Spuren (wie im Viewer) muss dekodierbar sein
        var mixArgs = MediaCommands.AudioMixArgs(c1.FilePath, stems, 0.0);
        var psi = new ProcessStartInfo(_ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in mixArgs) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!)
        {
            var buf = new byte[19200];
            int got = 0; var sw = Stopwatch.StartNew();
            while (got < buf.Length && sw.ElapsedMilliseconds < 8000)
            {
                int n = await p.StandardOutput.BaseStream.ReadAsync(buf.AsMemory(got, buf.Length - got));
                if (n <= 0) break;
                got += n;
            }
            Check(got == buf.Length, $"3-track mix decodable as PCM ({got}/{buf.Length})");
            try { p.Kill(true); } catch { /* ignore */ }
        }
        Console.WriteLine($"       remux: {c1.AudioTracks} audio tracks [{string.Join(", ", c1.GetAudioTitleList())}], {new FileInfo(c1.FilePath).Length / 1024} KB");

        // 2) Multi-Track ohne Titel → Fallback-Namen "Audio 1"…, Komprimieren (Software, Platzsparend = veryfast)
        string src2 = Path.Combine(dir, "MedalTVMultiTrack2.mp4");
        await MakeMultiTrackMp4Async(src2, withTitles: false, audioTracks: 2);
        var entry2 = new MedalClipEntry
        {
            SourceId = "test-multitrack-2", SourceKind = "clips", FilePath = src2, FileName = Path.GetFileName(src2),
            RelativePath = @"Clips\MultiTrack\" + Path.GetFileName(src2), SizeBytes = new FileInfo(src2).Length,
            Title = "Untitled Tracks Test", RecordedAtUtc = DateTime.UtcNow, RecordedOffsetMinutes = 60
        };
        var sw2 = Stopwatch.StartNew();
        var r2 = await MedalImportService.ImportOneAsync(entry2, new MedalImportOptions
        {
            Compress = true, Codec = VideoCodecKind.H264, EncoderMode = EncoderMode.Software, Preset = QualityPreset.SpaceSaving, AudioBitrateKbps = 128
        }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, r2.Status, "multi-track compress: " + r2.Message);
        var c2 = r2.Clip!;
        Equal(2, c2.AudioTracks, "both audio tracks kept (compress)");
        Equal("Audio 1,Audio 2", string.Join(",", c2.GetAudioTitleList()), "fallback names for untitled tracks");
        Equal("aac", c2.AudioCodec, "audio re-encoded to AAC");
        Equal("libx264", c2.Encoder, "software encoder used");
        Check(c2.SizeBytes > 20_000, $"compressed output plausible ({c2.SizeBytes} bytes)"); // Größenvergleich mit echten Medal-Clips läuft in TestMedalImport
        Console.WriteLine($"       compress (2 tracks, {sw2.ElapsedMilliseconds} ms): {new FileInfo(src2).Length / 1024} KB → {c2.SizeBytes / 1024} KB, titles [{string.Join(", ", c2.GetAudioTitleList())}]");

        // 3) Duplikat wird übersprungen
        var r3 = await MedalImportService.ImportOneAsync(entry, new MedalImportOptions { Compress = false }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Skipped, r3.Status, "multi-track duplicate skipped");

        // 4) Eigene ClipStudio-Master (Mix + Stems): Vorschau nutzt nur die Mix-Spur
        var mainLib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        var own = mainLib.GetById(_mainClipId) ?? throw new TestFailure("main clip missing");
        Equal(5, own.AudioTracks, "master clip has 5 audio tracks");
        Equal("0", string.Join(",", MediaCommands.BuildPreviewStems(own).Select(s => s.StreamIndex)), "master clip preview uses the mix track only");
    }

    private static async Task TestCloudLogic()
    {
        // --- settings normalisation & token protection ---
        var def = AppSettings.CreateDefault();
        Equal(false, def.Cloud.Enabled, "cloud off by default");
        Equal("keepAll", def.Cloud.RetentionMode, "default retention keep everything");
        Equal(true, def.Cloud.UseLanPreferentially, "LAN preferred by default");
        Equal(true, def.Cloud.UseLanForUploads, "LAN uploads default on");
        Equal(true, def.Cloud.UploadAuto, "auto upload default on");
        var norm = AppSettings.CreateDefault();
        norm.Cloud.RetentionMode = "CLOUDONLY";
        norm.Cloud.RetentionDays = 0;
        norm.Cloud.RetentionMaxGb = -5;
        norm.Cloud.CacheMaxGb = 0;
        norm.Normalize();
        Equal("cloudOnly", norm.Cloud.RetentionMode, "retention mode normalized");
        Equal(1, norm.Cloud.RetentionDays, "retention days clamped");
        Equal(1, norm.Cloud.RetentionMaxGb, "max GB clamped");
        Equal(1, norm.Cloud.CacheMaxGb, "cache GB clamped");

        // --- URL policy: public URL must be https, LAN URL may be http ---
        Equal(false, CloudSettings.IsHttpsUrl("http://cloud.example.test"), "http public URL rejected");
        Equal(true, CloudSettings.IsHttpsUrl("https://cloud.example.test"), "https public URL accepted");
        Equal(false, CloudSettings.IsHttpsUrl("ftp://cloud.example.test"), "non-http scheme rejected");
        Equal(true, CloudSettings.IsHttpUrl("http://192.168.1.50:8080"), "http LAN URL accepted");
        Equal(true, CloudSettings.IsHttpUrl("https://192.168.1.50:8443"), "https LAN URL accepted");
        Equal(false, CloudSettings.IsHttpUrl("not a url"), "garbage URL rejected");

        // Resolver never picks an http:// public URL (e.g. manually edited settings.json); LAN fallback still works.
        var httpPub = AppSettings.CreateDefault();
        httpPub.Cloud.Enabled = true;
        httpPub.Cloud.PublicUrl = "http://cloud.example.test";
        httpPub.Cloud.LanUrl = "http://192.168.1.50:8080";
        httpPub.Cloud.DeviceToken = CloudToken.Protect("csd_" + new string('B', 43));
        using (var c = new CloudClient(httpPub))
        {
            Equal("http://192.168.1.50:8080", c.CurrentBaseUrl, "http public URL is ignored, LAN URL is used");
        }
        var onlyHttpPub = AppSettings.CreateDefault();
        onlyHttpPub.Cloud.Enabled = true;
        onlyHttpPub.Cloud.PublicUrl = "http://cloud.example.test";
        onlyHttpPub.Cloud.DeviceToken = CloudToken.Protect("csd_" + new string('B', 43));
        using (var c = new CloudClient(onlyHttpPub))
        {
            bool threw = false;
            try { await c.ListAsync(); } catch (CloudApiException ex) { threw = ex.Code == "not_configured"; }
            Check(threw, "only an http:// public URL: requests fail with not_configured");
        }

        // FFmpeg TLS verification is explicit for https inputs only.
        var tlsArgs = new List<string>();
        CloudMediaInput.AppendTlsVerify(tlsArgs, "https://cloud.example.test/api/v1/clips/e/stream");
        Equal("-tls_verify,1", string.Join(",", tlsArgs), "https FFmpeg input pins -tls_verify 1");
        var plainArgs = new List<string>();
        CloudMediaInput.AppendTlsVerify(plainArgs, "http://192.168.1.50:8080/api/v1/clips/e/stream");
        Equal(0, plainArgs.Count, "http LAN input gets no tls_verify flag");
        var thumbArgs = MediaCommands.ThumbnailArgs("https://cloud.example.test/api/v1/clips/e/stream", 0, 1, Path.Combine(_dataDir, "t.jpg"), 480, "Authorization: Bearer x\r\n");
        int thumbTls = thumbArgs.IndexOf("-tls_verify");
        Check(thumbTls >= 0 && thumbTls + 1 < thumbArgs.Count && thumbArgs[thumbTls + 1] == "1" && thumbTls < thumbArgs.IndexOf("-i"), "MediaCommands adds -tls_verify 1 before -i for https inputs");

        string token = "csd_" + new string('A', 43);
        string stored = CloudToken.Protect(token);
        Check(stored != token && stored.Length > 10, "device token is not stored in plain text");
        Equal(token, CloudToken.Unprotect(stored), "token round trip");
        Equal(string.Empty, CloudToken.Unprotect("not-a-token"), "invalid token decrypts to empty");

        // --- merge: local+cloud, local only, tombstone, pending upload, cloud only ---
        LibraryClip Make(string id, string title, DateTimeOffset recorded, long size = 1000) => new()
        {
            Id = id, Title = title, Monitors = "Main Monitor", RecordedAtUtc = recorded, DurationSeconds = 30, SizeBytes = size,
            FileName = id + ".mkv", FilePath = Path.Combine(_dataDir, "clips", id + ".mkv"), Source = "clipstudio", Mode = "replay",
            VideoTracks = 1, AudioTracks = 1, VideoTitles = "Main Monitor", AudioTitles = "Mix", VideoCodec = "h264", AudioCodec = "aac",
            Width = 1920, Height = 1080, Fps = 60
        };
        var now = DateTimeOffset.UtcNow;
        string sha = new string('a', 64);
        string sha2 = new string('b', 64);
        var localBoth = Make("a", "Named", now.AddHours(-1)); localBoth.Sha256 = sha;
        var localOnly = Make("b", "Main Monitor", now.AddHours(-2));
        var localTomb = Make("c", "Main Monitor", now.AddHours(-3));
        var localPending = Make("d", "Main Monitor", now.AddHours(-4));
        var cloudA = new CloudClipDto { Id = "a", Title = "Named", Sha256 = sha, DeviceName = "Desktop", UpdatedAt = "2026-01-01T00:00:00Z", RecordedAtUtc = now.AddHours(-1).ToString("o"), Monitors = "Main Monitor", Duration = 30 };
        var cloudE = new CloudClipDto { Id = "e", Title = "Main Monitor", Monitors = "Main Monitor", Sha256 = sha2, DeviceName = "Laptop", UpdatedAt = "2026-01-02T00:00:00Z", RecordedAtUtc = now.AddHours(-5).ToString("o"), Duration = 45, VideoTracks = 1, AudioTracks = 1, Source = "clipstudio", Mode = "replay" };
        string cacheFile = CloudPaths.IndexCacheFile(_dataDir);
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(new { FetchedAtUtc = now, BaseUrl = "http://cloud.test", Clips = new[] { cloudA, cloudE }, Tombstones = new[] { "c" } }));
        var state = new CloudLibraryState(_dataDir);
        state.LoadCache();
        Equal(2, state.Clips.Count, "cloud state loaded from cache");
        Equal(false, state.Online, "cached state is offline until refreshed");

        var merged = state.Merge([localBoth, localOnly, localTomb, localPending],
            id => id == "d" ? (true, "Uploading 42%", (string?)null) : (false, null, null),
            id => id == "a");
        Equal(5, merged.Count, "merged clip count (4 local + 1 cloud-only)");
        var ma = merged.First(c => c.Id == "a");
        Check(ma.IsLocal && ma.IsCloud && !ma.IsCloudOnly && ma.CloudSha256 == sha && ma.DeviceName == "Desktop", "local+cloud clip carries both presences");
        Equal("Renaming queued", ma.PendingState, "pending rename flagged on merged clip");
        var mb = merged.First(c => c.Id == "b");
        Check(mb.IsLocal && !mb.IsCloud && !mb.CloudTombstone && !mb.PendingUpload && !string.IsNullOrWhiteSpace(mb.DeviceName), "local-only clip");
        var mc = merged.First(c => c.Id == "c");
        Check(mc.IsLocal && !mc.IsCloud && mc.CloudTombstone, "cloud tombstone flagged on local replica");
        var md = merged.First(c => c.Id == "d");
        Check(md.IsLocal && !md.IsCloud && md.PendingUpload && md.PendingState == "Uploading 42%", "pending upload flagged");
        var me = merged.First(c => c.Id == "e");
        Check(me.IsCloudOnly && me.IsCloud && !me.IsLocal && me.DeviceName == "Laptop" && string.IsNullOrEmpty(me.FilePath), "cloud-only clip");
        Equal("Untitled", ClipTitles.DisplayTitle(me), "auto title of cloud clip displays as Untitled");

        // --- presence & device filters ---
        Equal(4, new LibraryQuery { Presence = "local" }.Apply(merged).Count, "presence local");
        Equal("e", string.Join(",", new LibraryQuery { Presence = "cloudOnly" }.Apply(merged).Select(c => c.Id)), "presence cloud only");
        Equal("b,d", string.Join(",", new LibraryQuery { Presence = "notInCloud" }.Apply(merged).Select(c => c.Id).OrderBy(x => x)), "presence only on this PC excludes tombstones");
        Equal("a", string.Join(",", new LibraryQuery { Presence = "both" }.Apply(merged).Select(c => c.Id)), "presence both");
        Equal("a", string.Join(",", new LibraryQuery { Device = "desktop" }.Apply(merged).Select(c => c.Id)), "device filter case-insensitive");
        Equal("c", string.Join(",", new LibraryQuery { Text = "removed from cloud" }.Apply(merged).Select(c => c.Id)), "search finds removed from cloud");
        Equal("e", string.Join(",", new LibraryQuery { Text = "cloud only" }.Apply(merged).Select(c => c.Id)), "search finds cloud only");
        Equal("Laptop", merged.First(c => c.Id == "e").DeviceName, "cloud clip device name");

        // --- retention selection rules ---
        LibraryClip MakeCloud(string id, string title, string cloudSha, DateTimeOffset recorded, long size = 1000) => new()
        {
            Id = id, Title = title, CloudSha256 = cloudSha, RecordedAtUtc = recorded, SizeBytes = size, IsCloud = true, IsCloudOnly = true, DeviceName = "Desktop"
        };
        var cloudMap = new Dictionary<string, LibraryClip>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = MakeCloud("a", "Named", sha, now),
            ["pin"] = MakeCloud("pin", "Pinned", sha2, now),
            ["h"] = MakeCloud("h", "Hash differs", new string('c', 64), now),
            ["g"] = MakeCloud("g", "Local changed", new string('d', 64), now),
            ["old"] = MakeCloud("old", "Old", new string('e', 64), now),
            ["new"] = MakeCloud("new", "New", new string('f', 64), now),
            ["big1"] = MakeCloud("big1", "Big old", new string('1', 64), now),
            ["big2"] = MakeCloud("big2", "Big new", new string('2', 64), now)
        };
        static LibraryClip LocalFrom(string id, string title, string? localSha, bool pinned = false, DateTimeOffset? recorded = null, long size = 1000) => new()
        {
            Id = id, Title = title, Sha256 = localSha, Pinned = pinned, RecordedAtUtc = recorded ?? DateTimeOffset.UtcNow, SizeBytes = size,
            FileName = id + ".mkv", FilePath = "X:\\clips\\" + id + ".mkv", Source = "clipstudio", Mode = "replay", VideoTracks = 1, AudioTracks = 1
        };
        var locals = new List<LibraryClip>
        {
            LocalFrom("a", "Named", sha),
            LocalFrom("pin", "Pinned", sha2, pinned: true),
            LocalFrom("h", "Hash differs", sha),
            LocalFrom("g", "Local changed", new string('d', 64)),
            LocalFrom("old", "Old", new string('e', 64), recorded: now.AddDays(-20)),
            LocalFrom("new", "New", new string('f', 64), recorded: now.AddDays(-2)),
            LocalFrom("big1", "Big old", new string('1', 64), recorded: now.AddDays(-11), size: 700L * 1024 * 1024),
            LocalFrom("big2", "Big new", new string('2', 64), recorded: now.AddDays(-1), size: 700L * 1024 * 1024)
        };
        string? Verify(LibraryClip c) => c.Id == "g" ? new string('9', 64) : c.Sha256;
        bool Pending(string id) => id == "new";

        var cloudOnlyPolicy = new CloudSettings { Enabled = true, RetentionMode = "cloudOnly" };
        var ev = RetentionService.SelectEvictions(locals, cloudMap, cloudOnlyPolicy, Pending, now, Verify);
        // a + big1 + big2 are verified; pin is pinned; h cloud sha differs; g local hash changed; old/new have no cloud entry
        Equal("old,big1,big2,a", string.Join(",", ev.Select(c => c.Id)), "cloud-only policy evicts only verified non-pinned clips (oldest first)");

        var keepAll = new CloudSettings { Enabled = true, RetentionMode = "keepAll" };
        Equal(0, RetentionService.SelectEvictions(locals, cloudMap, keepAll, Pending, now, Verify).Count, "keep everything evicts nothing");
        var freeAll = RetentionService.SelectEvictions(locals, cloudMap, keepAll, Pending, now, Verify, freeUpAll: true);
        Equal("old,big1,big2,a", string.Join(",", freeAll.Select(c => c.Id)), "free up local space evicts all verified non-pinned clips");

        var daysPolicy = new CloudSettings { Enabled = true, RetentionMode = "days", RetentionDays = 10 };
        var evDays = RetentionService.SelectEvictions(locals, cloudMap, daysPolicy, Pending, now, Verify);
        Equal("old,big1", string.Join(",", evDays.Select(c => c.Id)), "days policy evicts verified clips older than N days (oldest first)");

        var maxPolicy = new CloudSettings { Enabled = true, RetentionMode = "maxGb", RetentionMaxGb = 1 };
        Equal("big1", string.Join(",", RetentionService.SelectEvictions(new[] { locals[6], locals[7] }, cloudMap, maxPolicy, _ => false, now, Verify).Select(c => c.Id)), "max GB evicts oldest verified clips until under the limit");
        var pendingSkip = new CloudSettings { Enabled = true, RetentionMode = "cloudOnly" };
        Equal(0, RetentionService.SelectEvictions(new[] { LocalFrom("a", "Named", sha) }, cloudMap, pendingSkip, _ => true, now, Verify).Count, "pending upload/patch blocks eviction");
        Equal(0, RetentionService.SelectEvictions(new[] { LocalFrom("a", "Renamed elsewhere", sha) }, cloudMap, pendingSkip, _ => false, now, Verify).Count, "title mismatch blocks eviction");

        // --- clip source resolver (local → cloud URL with bearer headers) ---
        var appSettings = AppSettings.CreateDefault();
        appSettings.Cloud.Enabled = true;
        appSettings.Cloud.PublicUrl = "https://cloud.example.test";
        appSettings.Cloud.DeviceToken = CloudToken.Protect(token);
        var cloudOnlyClip = new LibraryClip { Id = "e", FilePath = "", IsCloudOnly = true, IsCloud = true };
        var cloudSource = ClipSourceResolver.Resolve(appSettings, cloudOnlyClip, "http://192.168.1.50:8080");
        Check(cloudSource.IsAvailable && cloudSource.IsRemote, "cloud-only clip resolves to a remote source");
        Equal("http://192.168.1.50:8080/api/v1/clips/e/stream", cloudSource.Input, "cloud stream URL uses the resolved base URL");
        Check(cloudSource.Headers != null && cloudSource.Headers.Contains("Bearer " + token) && cloudSource.Headers.EndsWith("\r\n"), "cloud stream headers carry the device token");
        appSettings.Cloud.Enabled = false;
        var disabledSource = ClipSourceResolver.Resolve(appSettings, cloudOnlyClip, "http://192.168.1.50:8080");
        Check(!disabledSource.IsAvailable && !string.IsNullOrWhiteSpace(disabledSource.Error), "cloud-only clip unavailable when cloud is disabled");
        string localFile = Path.Combine(_dataDir, "clips", "local-source-test.mkv");
        File.WriteAllBytes(localFile, [1, 2, 3, 4]);
        var localClip = new LibraryClip { Id = "loc", FilePath = localFile, IsCloudOnly = false, IsCloud = true };
        var localSource = ClipSourceResolver.Resolve(appSettings, localClip, "http://192.168.1.50:8080");
        Check(localSource.IsAvailable && !localSource.IsRemote && localSource.Input == localFile && localSource.Headers == null, "local replica always plays from disk");

        // --- library.db migration: sha256 + pinned columns, MarkUploaded / SetPinned / DeleteLocalClip ---
        string libDir = Path.Combine(_testRoot, "cloud-lib");
        Directory.CreateDirectory(Path.Combine(libDir, "clips"));
        string fakeName = "fake-clip.mkv";
        File.WriteAllBytes(Path.Combine(libDir, "clips", fakeName), [1, 2, 3]);
        var lib = new LibraryService(libDir, _ffmpeg, _ffprobe);
        var fakeClip = new LibraryClip { Id = "fake", FileName = fakeName, FilePath = Path.Combine(libDir, "clips", fakeName), Title = "Fake", RecordedAtUtc = now, DurationSeconds = 1, Source = "clipstudio", Mode = "replay" };
        lib.Upsert(fakeClip);
        lib.MarkUploaded("fake", sha);
        lib.SetPinned("fake", true);
        var storedClip = lib.GetById("fake") ?? throw new TestFailure("fake clip missing");
        Equal(sha, storedClip.Sha256, "sha256 stored in library.db");
        Equal(true, storedClip.Pinned, "pinned stored in library.db");
        lib.Upsert(fakeClip); // a fresh probe (content changed / rename) clears the stale verified hash
        var afterUpsert = lib.GetById("fake")!;
        Check(afterUpsert.Pinned, "upsert keeps the pin flag");
        Check(string.IsNullOrEmpty(afterUpsert.Sha256), "upsert with unverified content clears the old sha256");
        lib.SetPinned("fake", false);
        Equal(false, lib.GetById("fake")!.Pinned, "unpin");
        Check(lib.DeleteLocalClip("fake"), "DeleteLocalClip succeeds");
        Check(!File.Exists(Path.Combine(libDir, "clips", fakeName)) && lib.GetById("fake") == null, "local clip file and row removed");
        await Task.CompletedTask;
    }

    private static async Task TestCloudIntegration()
    {
        // Locate the built cloud server (skip when the server project was not built in this configuration).
        string dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string config = Directory.GetParent(dir)?.Name ?? "Debug";
        string? root = dir;
        while (!string.IsNullOrEmpty(root) && !File.Exists(Path.Combine(root, "ClipStudio.slnx")))
            root = Directory.GetParent(root)?.FullName;
        if (string.IsNullOrEmpty(root)) throw new SkipException("repository root not found");
        string serverDll = Path.Combine(root, "server", "ClipStudio.Cloud", "bin", config, "net10.0", "ClipStudio.Cloud.dll");
        if (!File.Exists(serverDll)) throw new SkipException("server build not found: " + serverDll);

        string itRoot = Path.Combine(_testRoot, "cloud-it");
        Directory.CreateDirectory(itRoot);
        string clipsDir = Path.Combine(itRoot, "clips");
        string appDir = Path.Combine(itRoot, "app");
        Directory.CreateDirectory(clipsDir);
        Directory.CreateDirectory(appDir);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        string baseUrl = $"http://127.0.0.1:{port}";

        var psi = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(serverDll)!
        };
        psi.ArgumentList.Add(serverDll);
        psi.Environment["ASPNETCORE_URLS"] = baseUrl;
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["CLIPSTUDIO__DATA_CLIPS"] = clipsDir;
        psi.Environment["CLIPSTUDIO__DATA_APP"] = appDir;
        psi.Environment["CLIPSTUDIO__BASEURL"] = baseUrl;
        psi.Environment["CLIPSTUDIO__INSTANCE_NAME"] = "IT Cloud";
        psi.Environment["CLIPSTUDIO__ADMIN_USER"] = "admin";
        psi.Environment["CLIPSTUDIO__ADMIN_PASSWORD"] = "Integration-Test-Pass-123";
        psi.Environment["CLIPSTUDIO__TRANSCODE"] = "cpu";
        psi.Environment["CLIPSTUDIO__FFMPEG"] = _ffmpeg;
        psi.Environment["CLIPSTUDIO__FFPROBE"] = _ffprobe;
        var logs = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (logs) logs.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (logs) logs.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        CloudClient? client = null;
        CloudUploadQueue? queue = null;
        try
        {
            using var probeHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var deadline = DateTime.UtcNow.AddSeconds(30);
            bool up = false;
            while (DateTime.UtcNow < deadline)
            {
                if (proc.HasExited) throw new TestFailure("cloud server exited early: " + logs);
                try
                {
                    var r = await probeHttp.GetAsync(baseUrl + "/api/v1/clips");
                    if (r.StatusCode == HttpStatusCode.Unauthorized) { up = true; break; }
                }
                catch { /* not yet */ }
                await Task.Delay(150);
            }
            if (!up) throw new TestFailure("cloud server did not become reachable: " + logs);

            // Admin login + device creation via the public web API.
            var cookies = new CookieContainer();
            using var adminHttp = new HttpClient(new HttpClientHandler { CookieContainer = cookies, UseCookies = true }) { BaseAddress = new Uri(baseUrl) };
            var loginResp = await adminHttp.PostAsync("/api/auth/login", new StringContent(JsonSerializer.Serialize(new { username = "admin", password = "Integration-Test-Pass-123" }), Encoding.UTF8, "application/json"));
            Check(loginResp.IsSuccessStatusCode, "IT admin login");
            using var loginDoc = JsonDocument.Parse(await loginResp.Content.ReadAsStringAsync());
            string csrf = loginDoc.RootElement.GetProperty("csrf").GetString()!;
            using var devReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/devices") { Content = new StringContent(JsonSerializer.Serialize(new { name = "Test PC" }), Encoding.UTF8, "application/json") };
            devReq.Headers.TryAddWithoutValidation("X-CSRF", csrf);
            var devResp = await adminHttp.SendAsync(devReq);
            Check(devResp.IsSuccessStatusCode, "IT create device");
            using var devDoc = JsonDocument.Parse(await devResp.Content.ReadAsStringAsync());
            string token = devDoc.RootElement.GetProperty("token").GetString()!;

            var settings = AppSettings.CreateDefault();
            settings.Cloud.Enabled = true;
            // The local test server speaks plain HTTP, so it is configured as LAN URL (public URLs require https://).
            settings.Cloud.LanUrl = baseUrl;
            settings.Cloud.DeviceToken = CloudToken.Protect(token);
            settings.Cloud.DeviceName = "Test PC";
            client = new CloudClient(settings);
            var test = await client.TestConnectionAsync();
            Check(test.Ok, "TestConnectionAsync: " + test.Message);
            Equal("IT Cloud", test.InstanceName, "connection test returns instance name");
            Check((await client.ListAsync()).Clips.Count == 0, "fresh cloud list is empty");

            // Generate a real clip and upload it through CloudClient (progress, SHA-256 verification).
            string clipId = Guid.NewGuid().ToString("N");
            string clipFile = Path.Combine(itRoot, "cloud-upload.mkv");
            await RunFfmpegAsync([
                "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
                "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
                "-t", "2", "-map", "0:v:0", "-map", "1:a:0", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "96k", "-ac", "2", "-metadata", "title=Main Monitor",
                "-metadata", "CLIPSTUDIO_ID=" + clipId, "-metadata", "CLIPSTUDIO_DURATION=2", "-metadata", "CLIPSTUDIO_MODE=replay",
                "-metadata", "CLIPSTUDIO_SOURCE=clipstudio", "-metadata", "CLIPSTUDIO_MONITORS=Main Monitor",
                "-metadata", "CLIPSTUDIO_ENCODER=libx264", "-metadata:s:v:0", "title=Main Monitor", "-metadata:s:a:0", "title=Mix",
                "-f", "matroska", clipFile
            ], "IT clip generation");
            string localSha = (await CloudHash.Sha256FileAsync(clipFile)).ToLowerInvariant();
            double lastProgress = 0;
            var dto = await client.UploadAsync(clipFile, clipId, new Progress<double>(p => lastProgress = Math.Max(lastProgress, p)));
            Equal(clipId, dto.Id, "uploaded clip id");
            Equal(localSha, dto.Sha256.ToLowerInvariant(), "server-confirmed sha256 matches local hash");
            Check(lastProgress >= 99, $"upload progress reached 100 (got {lastProgress:0.0})");
            var listed = await client.ListAsync();
            Check(listed.Clips.Any(c => c.Id == clipId), "uploaded clip appears in cloud list");
            var cloudItem = listed.Clips.First(c => c.Id == clipId);
            Equal("Untitled", cloudItem.DisplayTitle, "auto title displays as Untitled in cloud DTO");
            byte[]? thumb = await client.DownloadThumbAsync(clipId);
            Check(thumb != null && thumb.Length > 500 && thumb[0] == 0xFF && thumb[1] == 0xD8, "cloud thumbnail downloaded as JPEG");

            string downloaded = await client.DownloadClipAsync(clipId, Path.Combine(itRoot, "download.mkv"));
            Check(File.Exists(downloaded) && new FileInfo(downloaded).Length == new FileInfo(clipFile).Length, "DownloadClipAsync returns the full MKV");
            byte[] downloadedBytes = await File.ReadAllBytesAsync(downloaded);
            byte[] uploadedBytes = await File.ReadAllBytesAsync(clipFile);
            Check(downloadedBytes.SequenceEqual(uploadedBytes), "downloaded clip bytes equal uploaded bytes");

            // Cloud-only clip playback/export source with bearer headers.
            var mergedState = new CloudLibraryState(_dataDir);
            // use a dedicated state so the shared cache is not polluted
            mergedState = new CloudLibraryState(itRoot);
            Directory.CreateDirectory(Path.Combine(itRoot, "cache", "cloud"));
            File.WriteAllText(CloudPaths.IndexCacheFile(itRoot), JsonSerializer.Serialize(new { FetchedAtUtc = DateTimeOffset.UtcNow, BaseUrl = baseUrl, Clips = new[] { cloudItem }, Tombstones = Array.Empty<string>() }));
            mergedState.LoadCache();
            var cloudOnly = mergedState.Merge([]).FirstOrDefault(c => c.Id == clipId);
            Check(cloudOnly != null && cloudOnly.IsCloudOnly, "cloud-only merge entry created");
            var source = ClipSourceResolver.Resolve(settings, cloudOnly!, baseUrl);
            Check(source.IsAvailable && source.IsRemote && source.Headers != null, "cloud-only clip resolves to authenticated stream URL");
            string exportDir = Path.Combine(itRoot, "exports");
            string exported = await ExportService.ExportAudioOnlyAsync(_ffmpeg, source.Input, "Cloud Test", clipId,
                new AudioExportOptions
                {
                    OutputDirectory = exportDir, Format = AudioExportFormat.Wav, StartSeconds = 0, EndSeconds = 1.0,
                    AudioTracks = [new ExportAudioTrack { StreamIndex = 0, Title = "Mix", Gain = 1.0, Enabled = true }]
                }, source.Headers);
            Check(File.Exists(exported) && new FileInfo(exported).Length > 50_000, "audio-only export from cloud URL works (" + exported + ")");

            // Real playback cache: verified download, local resolver hit, sidecar, clear.
            string? cached = await CloudPlaybackCache.EnsureAsync(client, cloudOnly!, AppPaths.DataDir, 1);
            Check(cached != null && File.Exists(cached) && new FileInfo(cached).Length == new FileInfo(clipFile).Length, "playback cache downloads the full verified MKV");
            Check(File.Exists(cached + ".sha256") && File.ReadAllText(cached + ".sha256").Trim().Equals(localSha, StringComparison.OrdinalIgnoreCase), "playback cache writes version sidecar");
            var cachedSource = ClipSourceResolver.Resolve(settings, cloudOnly!, baseUrl);
            Check(cachedSource.IsAvailable && !cachedSource.IsRemote && cachedSource.Headers == null, "cloud-only clip resolves to the local playback cache");
            Check(CloudPlaybackCache.Clear(AppPaths.DataDir) > 0 && CloudPlaybackCache.GetStats(AppPaths.DataDir).Files == 0, "Clear playback cache removes cached MKVs");

            // Rename via PATCH → server retags MKV → updated title visible in list.
            var patched = await client.PatchTitleAsync(clipId, "Cloud Renamed");
            Equal("Cloud Renamed", patched.Title, "PATCH returns new title");
            bool renamed = false;
            for (int i = 0; i < 80; i++)
            {
                var l = await client.ListAsync();
                var c = l.Clips.FirstOrDefault(x => x.Id == clipId);
                if (c != null && c.Title == "Cloud Renamed" && !c.PendingRetag) { renamed = true; break; }
                await Task.Delay(250);
            }
            Check(renamed, "server retag job completed and list shows new title");

            // Upload queue integration: persistent queue → UploadCompleted event → clip in cloud.
            string clip2Id = Guid.NewGuid().ToString("N");
            string clip2File = Path.Combine(itRoot, "cloud-queue.mkv");
            File.Copy(clipFile, clip2File);
            // A different file name/content ID requires its own CLIPSTUDIO_ID tag: remux quickly with ffmpeg.
            await RunFfmpegAsync(["-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-i", clipFile, "-map", "0", "-c", "copy", "-metadata", "CLIPSTUDIO_ID=" + clip2Id, "-f", "matroska", clip2File], "IT queue clip");
            string queueRoot = Path.Combine(itRoot, "queue");
            Directory.CreateDirectory(queueRoot);
            queue = new CloudUploadQueue(() => settings, client, queueRoot);
            var completed = new TaskCompletionSource<CloudUploadCompleted>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.UploadCompleted += e => { if (e.ClipId == clip2Id) completed.TrySetResult(e); };
            queue.Enqueue(clip2File, clip2Id);
            queue.Start();
            var done = await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Equal(clip2Id, done.ClipId, "queued upload completed");
            Equal((await CloudHash.Sha256FileAsync(clip2File)).ToLowerInvariant(), done.Sha256.ToLowerInvariant(), "queued upload confirmed sha256");
            Check((await client.ListAsync()).Clips.Any(c => c.Id == clip2Id), "queued upload visible in cloud list");
            Check(File.Exists(CloudPaths.UploadQueueFile(queueRoot)), "persistent queue file written");

            // Permanent failure (audio-only clips are rejected by the server with 400 no_video): must not retry forever.
            string audioOnlyId = Guid.NewGuid().ToString("N");
            string audioOnlyFile = Path.Combine(itRoot, "audio-only-queue.mkv");
            await RunFfmpegAsync(["-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1",
                "-c:a", "libopus", "-metadata", "CLIPSTUDIO_ID=" + audioOnlyId, "-metadata", "CLIPSTUDIO_DURATION=1", "-f", "matroska", audioOnlyFile], "IT audio-only clip");
            queue.Enqueue(audioOnlyFile, audioOnlyId);
            bool failedState = false;
            for (int i = 0; i < 60; i++)
            {
                if (queue.Snapshot().Uploads.Any(u => u.ClipId == audioOnlyId && u.Failed)) { failedState = true; break; }
                await Task.Delay(200);
            }
            Check(failedState, "permanent upload failure (no_video) is marked failed instead of retrying");
            queue.ClearFailed();
            Check(!queue.Snapshot().Uploads.Any(u => u.ClipId == audioOnlyId), "ClearFailed removes permanently failed uploads");
            queue.Stop();

            // Delete (tombstone) via device token.
            await client.DeleteClipAsync(clipId);
            var afterDelete = await client.ListAsync();
            Check(!afterDelete.Clips.Any(c => c.Id == clipId), "deleted clip no longer in active list");
            Check(afterDelete.Deleted.Any(d => d.Id == clipId), "deleted clip listed as tombstone");
            Console.WriteLine("       upload/list/thumb/stream/export/PATCH/DELETE + queue verified against the real server");
        }
        finally
        {
            try { queue?.Dispose(); } catch { /* ignore */ }
            try { client?.Dispose(); } catch { /* ignore */ }
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            try { proc.WaitForExit(3000); } catch { /* ignore */ }
        }
    }

    private static Task TestMedalLibraryTitles()
    {
        // Compact tagged metadata blobs as stored by Medal v4 in contents.metadata (tag = len<<4 | type; 0xC7 = extended length).
        byte[] MakeBlob(string? title)
        {
            var bytes = new List<byte> { 0xdc, 0x1e, 0xa7, 0x57, (byte)'t', (byte)'i', (byte)'t', (byte)'l', (byte)'e' };
            if (title == null) { bytes.Add(0x07); } // empty string
            else
            {
                byte[] t = Encoding.UTF8.GetBytes(title);
                if (t.Length < 12) bytes.Add((byte)((t.Length << 4) | 7));
                else { bytes.Add(0xc7); bytes.Add((byte)t.Length); }
                bytes.AddRange(t);
            }
            // some trailing fields to make sure the decoder ignores the rest
            bytes.AddRange([0xc7, 0x0c, (byte)'c', (byte)'l', (byte)'i', (byte)'p', (byte)'D', (byte)'u', (byte)'r', (byte)'a', (byte)'t', (byte)'i', (byte)'o', (byte)'n', 0x85, (byte)'6', (byte)'.', (byte)'3', (byte)'3', (byte)'3', (byte)'3', (byte)'0', (byte)'8']);
            return bytes.ToArray();
        }

        Equal("multi test", MedalMetadataDecoder.ExtractTitle(MakeBlob("multi test")), "short custom clip name");
        Equal("testetsttettdttettet", MedalMetadataDecoder.ExtractTitle(MakeBlob("testetsttettdttettet")), "long custom clip name (extended length)");
        // Emojis, quotes and special characters in Medal names (multi-byte UTF-8, extended length)
        string fancy = "🔥 Clutch \"1v3\" – 100% 🎯 / 🚀";
        Equal(fancy, MedalMetadataDecoder.ExtractTitle(MakeBlob(fancy)), "emoji / special character clip name");
        // Stale length byte (longer than the real string, followed by binary fields) must still yield the valid prefix
        var fancyBytes = Encoding.UTF8.GetBytes(fancy);
        var stale = new List<byte> { 0xdc, 0x1e, 0xa7, 0x57, (byte)'t', (byte)'i', (byte)'t', (byte)'l', (byte)'e', 0xc7, 250 };
        stale.AddRange(fancyBytes);
        stale.AddRange([0x00, 0xFF, 0x01, 0x02]);
        Equal(fancy, MedalMetadataDecoder.ExtractTitle(stale.ToArray()), "oversized length byte still decodes the title");
        // Cut-off emoji sequence at the end must not crash or produce U+FFFD
        var cutTitle = Encoding.UTF8.GetBytes("Test 🎮");
        var cut = new List<byte> { 0xdc, 0x1e, 0xa7, 0x57, (byte)'t', (byte)'i', (byte)'t', (byte)'l', (byte)'e', 0xc7, (byte)cutTitle.Length };
        cut.AddRange(cutTitle.Take(cutTitle.Length - 2)); // remove last 2 bytes of the 4-byte emoji
        Equal("Test", MedalMetadataDecoder.ExtractTitle(cut.ToArray()), "cut-off emoji does not leak a replacement character");
        Equal("", MedalMetadataDecoder.ExtractTitle(MakeBlob(null)), "empty title");
        Equal("", MedalMetadataDecoder.ExtractTitle(null), "null blob");
        Equal("", MedalMetadataDecoder.ExtractTitle([1, 2, 3]), "garbage blob");

        // Synthetic Medal v4 folder + library database; scanning must pick the custom clip names.
        string root = Path.Combine(_testRoot, "medal-v4");
        string clipsDir = Path.Combine(root, "Clips", "Moonlight Game Streaming");
        string dbDir = Path.Combine(root, "Databases");
        Directory.CreateDirectory(clipsDir);
        Directory.CreateDirectory(dbDir);
        string f1 = Path.Combine(clipsDir, "MedalTVMoonlightGameStreaming20260101000000001.mp4");
        string f2 = Path.Combine(clipsDir, "MedalTVMoonlightGameStreaming20260101000000002.mp4");
        File.WriteAllBytes(f1, new byte[4096]);
        File.WriteAllBytes(f2, new byte[4096]);
        string dbPath = Path.Combine(dbDir, "medal-test.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE contents(video_path TEXT, metadata BLOB); INSERT INTO contents VALUES(@p1, @m1); INSERT INTO contents VALUES(@p2, @m2);";
            cmd.Parameters.AddWithValue("@p1", f1);
            cmd.Parameters.AddWithValue("@m1", MakeBlob("multi test"));
            cmd.Parameters.AddWithValue("@p2", f2);
            cmd.Parameters.AddWithValue("@m2", MakeBlob(""));
            cmd.ExecuteNonQuery();
        }
        var inv = MedalInventoryScanner.Scan(root, includeClips: true, includeEdits: false, clipsJsonPath: Path.Combine(root, "missing-clips.json"));
        Equal(2, inv.Entries.Count, "two Medal clips scanned");
        var e1 = inv.Entries.First(e => e.FileName == Path.GetFileName(f1));
        var e2 = inv.Entries.First(e => e.FileName == Path.GetFileName(f2));
        Equal("multi test", e1.Title, "custom Medal name from library database");
        Equal(true, e1.FromMetadata, "database title marks entry as metadata-backed");
        Equal("Moonlight Game Streaming", e2.Title, "empty database title falls back to Medal folder/category name");
        Equal(1, inv.LibraryDbTitles, "library DB title counter");
        Console.WriteLine($"       Medal v4 DB titles: '{e1.Title}' (from DB), fallback '{e2.Title}'");
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ ffmpeg-Helfer

    private static async Task TestNewSettingsAndStorageAnalyzer()
    {
        var s = AppSettings.CreateDefault();
        Equal(false, s.MicNoiseGateEnabled, "noise gate off by default");
        Equal(true, s.AutoUpdateEnabled, "auto update on by default");
        Equal(false, s.LibraryListView, "grid view by default");
        Equal(1, s.LibraryCardSize, "medium cards by default");
        Equal(300, s.PreviewHoverDelayMs, "default hover delay");
        Equal(100, s.PreviewSoundVolume, "default preview volume");
        s.PreviewHoverDelayMs = 99999; s.PreviewSoundVolume = 500; s.LibraryCardSize = 9;
        s.Normalize();
        Equal(2000, s.PreviewHoverDelayMs, "hover delay clamped");
        Equal(100, s.PreviewSoundVolume, "preview volume clamped");
        Equal(2, s.LibraryCardSize, "card size clamped");

        var dir = Path.Combine(_testRoot, "analyzer");
        Directory.CreateDirectory(dir);
        byte[] payload = new byte[1_200_000];
        new Random(7).NextBytes(payload);
        string a = Path.Combine(dir, "a.mkv"), b = Path.Combine(dir, "b.mkv"), c = Path.Combine(dir, "c.mkv");
        await File.WriteAllBytesAsync(a, payload);
        await File.WriteAllBytesAsync(b, payload);
        await File.WriteAllBytesAsync(c, new byte[2_000_000]);
        var clips = new List<LibraryClip>
        {
            new() { Id = "a", FileName = "a.mkv", FilePath = a, Title = "Alpha", RecordedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-3) },
            new() { Id = "b", FileName = "b.mkv", FilePath = b, Title = "Beta", RecordedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2) },
            new() { Id = "c", FileName = "c.mkv", FilePath = c, Title = "Gamma", RecordedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }
        };
        var res = await StorageAnalyzer.AnalyzeAsync(clips, dir);
        Equal(3, res.ClipCount, "analyzer clip count");
        Equal(4_400_000L, res.TotalBytes, "analyzer total bytes");
        Equal("c", res.Largest[0].Id, "largest clip first");
        Equal(1, res.DuplicateGroups.Count, "duplicate group count");
        Equal(2, res.DuplicateGroups[0].Clips.Count, "duplicate group size");
        Equal(1_200_000L, res.DuplicateWastedBytes, "duplicate wasted bytes");
        Equal(2, res.HashedFiles, "only same-size candidates hashed");
        var upd = new UpdateInfo { LatestVersion = new Version(9, 8, 7), Tag = "v9.8.7" };
        Check(UpdateService.GetInstallerPath(upd).EndsWith("ClipStudio-Setup-9.8.7.exe", StringComparison.OrdinalIgnoreCase), "update installer path");
        string hex = new string('a', 64);
        Equal(hex, UpdateService.ParseChecksumManifest($"{hex} *ClipStudio-Setup-9.8.7.exe\n", "ClipStudio-Setup-9.8.7.exe"), "SHA256SUMS sha256sum format");
        Equal(hex, UpdateService.ParseChecksumManifest($"other {new string('b', 64)}\r\nSHA256 (ClipStudio-Setup-9.8.7.exe) = {hex}\r\n", "ClipStudio-Setup-9.8.7.exe"), "SHA256SUMS BSD format");
        Check(UpdateService.ParseChecksumManifest($"{hex}  other.exe", "ClipStudio-Setup-9.8.7.exe") == null, "checksum manifest ignores other files");

        // Playback cache: LRU enforcement by size + sidecar helpers.
        string cacheDir = Path.Combine(dir, "cache-data");
        string pbDir = CloudPaths.PlaybackCacheDir(cacheDir);
        Directory.CreateDirectory(pbDir);
        string oldFile = Path.Combine(pbDir, "old.mkv"), newFile = Path.Combine(pbDir, "new.mkv");
        File.WriteAllBytes(oldFile, new byte[2_000_000]);
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddHours(-2));
        File.WriteAllBytes(newFile, new byte[2_000_000]);
        CloudPlaybackCache.EnforceLimit(cacheDir, 1, newFile); // 1 GB limit is not reached -> both stay
        Check(File.Exists(oldFile) && File.Exists(newFile), "playback cache under limit keeps files");
        var stats = CloudPlaybackCache.GetStats(cacheDir);
        Equal(2, stats.Files, "playback cache counts mkv files");
        var cachedClip = new LibraryClip { Id = "abc123", CloudSha256 = "deadbeef" };
        File.WriteAllBytes(Path.Combine(pbDir, "abc123.mkv"), new byte[2048]);
        File.WriteAllText(Path.Combine(pbDir, "abc123.mkv.sha256"), "deadbeef");
        Check(CloudPlaybackCache.FindCached(cacheDir, cachedClip) != null, "playback cache finds matching version");
        cachedClip.CloudSha256 = "changed";
        Check(CloudPlaybackCache.FindCached(cacheDir, cachedClip) == null, "playback cache ignores stale version");
        CloudPlaybackCache.Remove(cacheDir, "abc123");
        Check(!File.Exists(Path.Combine(pbDir, "abc123.mkv")), "playback cache remove deletes mkv and sidecar");
        CloudPlaybackCache.Clear(cacheDir);
        Equal(0, CloudPlaybackCache.GetStats(cacheDir).Files, "playback cache clear empties cache");
        var fav = new LibraryQuery { PinnedOnly = true }.Apply([
            new LibraryClip { Id = "fav", Pinned = true },
            new LibraryClip { Id = "plain", Pinned = false }
        ]);
        Equal(1, fav.Count, "favorites filter only pinned clips");
        Equal("fav", fav[0].Id, "favorites filter keeps pinned clip");
    }

    private static async Task TestSpotifyStemSeparation()
    {
        string dir = Path.Combine(_testRoot, "spotify-test");
        Directory.CreateDirectory(dir);
        await using var engine = new AudioEngine();
        var waiter = new ClipWaiter();
        engine.ClipFinalized += waiter.OnClip;
        engine.ClipFailed += waiter.OnError;
        var cap = new CaptureOptions { MicEnabled = false, DiscordEnabled = false, SpotifyEnabled = true, PcEnabled = true, ClipLengthFrames = 2 * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = dir, FfmpegPath = _ffmpeg, FfprobePath = _ffprobe, AudioCodec = AudioCodecKind.Flac, AudioBitrateKbps = 192 };
        await engine.StartSyntheticAsync(cap, outOpt);
        int frames = 2 * 48000;
        // Simulate the real-world startup latency offset between two process-loopback clients: the PC stream
        // contains the Spotify signal shifted by lagFrames plus independent game/app tones.
        int lagFrames = 733; // ~15.3 ms
        int spotifyFrames = frames + lagFrames;
        float[] spotify = new float[spotifyFrames * 2], pc = new float[frames * 2];
        float[] spotifyLeft = new float[spotifyFrames], otherLeft = new float[frames];
        var rngSpotify = new Random(1234);
        for (int i = 0; i < spotifyFrames; i++)
        {
            double t = i / Sr;
            float s = (float)(0.15 * Math.Sin(2 * Math.PI * 440 * t) + 0.08 * Math.Sin(2 * Math.PI * 660 * t) + 0.06 * Math.Sin(2 * Math.PI * 990 * t) + (rngSpotify.NextDouble() * 2 - 1) * 0.10);
            spotify[i * 2] = s;
            spotify[i * 2 + 1] = s;
            spotifyLeft[i] = s;
        }
        var rngOther = new Random(5678);
        for (int i = 0; i < frames; i++)
        {
            double t = i / Sr;
            float s = spotifyLeft[i + lagFrames];
            float o = (float)(0.16 * Math.Sin(2 * Math.PI * 1310 * t) + 0.09 * Math.Sin(2 * Math.PI * 1777 * t) + (rngOther.NextDouble() * 2 - 1) * 0.05);
            otherLeft[i] = o;
            pc[i * 2] = s + o;
            pc[i * 2 + 1] = s + o;
        }
        engine.InjectSyntheticAtFrame(TrackKind.Spotify, 0, spotify);
        engine.InjectSyntheticAtFrame(TrackKind.Pc, 0, pc);
        await Task.Delay(1400);
        Check(engine.SaveReplayClipNow(), "synthetic clip requested");
        var wave = new float[4][];
        for (int t = 0; t < 4; t++) wave[t] = new float[300];
        engine.ReadWaveColumns(300, wave);
        Check(wave[2].Skip(270).All(v => v > 0.001f), "Spotify live waveform strip is continuous (no dropped columns)");
        Check(wave[3].Skip(270).All(v => v > 0.001f), "PC live waveform strip excludes Spotify but stays continuous");
        var res = await waiter.NextAsync(20, "Spotify separation");
        await engine.StopAsync();
        Equal(5, res.AudioTrackCount, "five audio tracks (Mix, Mic, Discord, Spotify, PC)");
        static async Task<float[]> DecodeLeftAsync(string ffmpeg, string path, int audioStream)
        {
            var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in new[] { "-v", "error", "-i", path, "-map", $"0:a:{audioStream}", "-f", "f32le", "-ac", "2", "-ar", "48000", "-" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new TestFailure("ffmpeg could not be started");
            using var ms = new MemoryStream();
            await p.StandardOutput.BaseStream.CopyToAsync(ms);
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new TestFailure("audio extract failed: " + await p.StandardError.ReadToEndAsync());
            byte[] raw = ms.ToArray();
            int frames = raw.Length / 8;
            if (frames == 0) throw new TestFailure("no audio decoded");
            var left = new float[frames];
            for (int i = 0; i < frames; i++) left[i] = BitConverter.ToSingle(raw, i * 8);
            return left;
        }
        static (double corr, double rmsErr) Compare(float[] actual, float[] expected)
        {
            int n = Math.Min(actual.Length, expected.Length);
            double sa = 0, se = 0, sae = 0, err = 0;
            for (int i = 0; i < n; i++)
            {
                double a = actual[i], e = expected[i];
                sa += a * a; se += e * e; sae += a * e; err += (a - e) * (a - e);
            }
            double corr = sae / Math.Sqrt(Math.Max(1e-12, sa * se));
            return (corr, Math.Sqrt(err / Math.Max(1, n)));
        }
        float[] gotSpotify = await DecodeLeftAsync(_ffmpeg, res.MkvPath, 3);
        float[] gotPc = await DecodeLeftAsync(_ffmpeg, res.MkvPath, 4);
        var spotCmp = Compare(gotSpotify, spotifyLeft);
        var pcCmp = Compare(gotPc, otherLeft);
        Console.WriteLine($"       spotify stem: corr={spotCmp.corr:0.0000} rmsErr={spotCmp.rmsErr:0.0000} | PC(other) stem: corr={pcCmp.corr:0.0000} rmsErr={pcCmp.rmsErr:0.0000}");
        Check(spotCmp.corr > 0.98 && spotCmp.rmsErr < 0.02, "Spotify stem contains Spotify unmodified");
        Check(pcCmp.corr > 0.98 && pcCmp.rmsErr < 0.03, "PC Audio stem has time-shifted Spotify subtracted and keeps other audio");
    }

    private static async Task RunFfmpegAsync(string[] args, string what)
    {
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new TestFailure("FFmpeg could not be started.");
        string err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new TestFailure($"{what} failed: {err[^Math.Min(600, err.Length)..]}");
    }

    private sealed record StreamInfo(string Type, string Codec, string Title);

    private static async Task<List<StreamInfo>> ProbeStreamsAsync(string path)
    {
        var psi = new ProcessStartInfo(_ffprobe)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var a in new[] { "-v", "error", "-show_entries", "stream=codec_type,codec_name:stream_tags=title", "-of", "json", path })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new TestFailure("ffprobe could not be started.");
        string json = await p.StandardOutput.ReadToEndAsync();
        string err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new TestFailure("ffprobe error: " + err);
        var list = new List<StreamInfo>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                string type = s.TryGetProperty("codec_type", out var ct) ? ct.GetString() ?? "" : "";
                string codec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                string title = "";
                if (s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("title", out var tt)) title = tt.GetString() ?? "";
                list.Add(new StreamInfo(type, codec, title));
            }
        }
        return list;
    }
}
