using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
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
            _ffmpeg = FfmpegLocator.Find(true) ?? throw new InvalidOperationException("FFmpeg wurde nicht gefunden.");
            _ffprobe = FfmpegLocator.FindFfprobe() ?? Path.Combine(Path.GetDirectoryName(_ffmpeg)!, "ffprobe.exe");
            if (!File.Exists(_ffprobe)) throw new InvalidOperationException("ffprobe wurde nicht gefunden.");
            AppPaths.SetDataDir(_dataDir, persist: false);
            AppPaths.EnsureDirectories();
            Console.WriteLine($"FFmpeg:  {_ffmpeg}");
            Console.WriteLine($"ffprobe: {_ffprobe}");
            Console.WriteLine($"Daten:   {_dataDir}\n");

            await RunTest("Einstellungen & Datenordner (v2, Schema 2)", TestSettingsAndPaths);
            await RunTest("Qualitätsberater: Presets, Ampel, GB/Min & RAM-Schätzung", TestQualityAdvisor);
            await RunTest("Benennung & Auto-Titel aus Monitoren", TestNaming);
            await RunTest("FFmpeg/Encoder-Erkennung (Hardware/Software, Cache)", TestEncoders);
            await RunTest("DXGI-Monitor-Erkennung", TestMonitors);
            await RunTest("Medal-Scanner ignoriert Top Clips, editor\\ und Imported", TestMedalScannerFilters);
            await RunTest("Replay mit Video+Audio: RAM-Puffer → Master-MKV mit Tags → library.db", TestReplayVideoAudioMaster);
            await RunTest("Bibliothek: Neuaufbau aus MKVs, Verschieben, externe MKV, Umbenennen", TestLibraryRebuildAndRename);
            await RunTest("Export: MP4 (H.264/AAC) & MKV (Video-Copy/Opus), Master bleibt unverändert", TestExport);
            await RunTest("Daueraufnahme: genau eine MKV pro Session, F9 deaktiviert", TestContinuous);
            await RunTest("Medal-Import: Remux, Komprimieren, kein Duplikat, Checkup & Nachimport", TestMedalImport);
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
                Console.WriteLine("\nTestdateien behalten unter: " + _testRoot);
            }
        }

        Console.WriteLine($"\n{_passed} bestanden, {_skipped} übersprungen, {_failures} fehlgeschlagen");
        Console.WriteLine(_failures == 0 ? "ALLE TESTS BESTANDEN" : $"{_failures} TEST(S) FEHLGESCHLAGEN");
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
            throw new TestFailure($"{what}: erwartet '{expected}', tatsächlich '{actual}'");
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
        Equal(false, def.OverlayEnabled, "Overlay standardmäßig aus");
        Equal(0u, def.HotkeyModifiers, "Hotkey-Modifikatoren Standard");
        Equal(0x78u, def.HotkeyKey, "Hotkey Standard F9");
        Equal(300, def.ClipLengthSeconds, "Clip-Länge Standard 5 Min");
        Equal(60, def.Video.Fps, "FPS Standard");
        Equal(VideoCodecKind.Hevc, def.Video.Codec, "Codec Standard HEVC");
        Equal(QualityPreset.Balanced, def.Video.Preset, "Preset Standard Ausgewogen");
        Equal(AudioCodecKind.Opus, def.Video.AudioCodec, "Audio-Codec Standard Opus");
        Equal(false, def.Video.Enabled, "Video standardmäßig aus");

        Check(Directory.Exists(AppPaths.ConfigDir) && Directory.Exists(AppPaths.ClipsDir) && Directory.Exists(AppPaths.CacheDir) && Directory.Exists(AppPaths.LogsDir),
            "Datenordner-Struktur (clips, config, cache, logs) fehlt");
        Equal(Path.Combine(_dataDir, "library.db"), AppPaths.LibraryDbPath, "library.db-Pfad");

        var s = def.Clone();
        s.ClipLengthSeconds = 120;
        s.HotkeyModifiers = 0x0002 | 0x0004;
        s.HotkeyKey = 0x77;
        s.ClipSoundEnabled = false;
        s.ClipSoundVolume = 12;
        s.ClipSoundPath = @"C:\tmp\pop.wav";
        s.OverlayEnabled = true;
        s.OverlayText = "Gespeichert!";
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
        Equal(120, loaded.ClipLengthSeconds, "ClipLengthSeconds geladen");
        Equal(120, loaded.Video.ClipLengthSeconds, "Video.ClipLengthSeconds gespiegelt");
        Equal(0x0006u, loaded.HotkeyModifiers, "Hotkey-Modifikatoren");
        Equal(0x77u, loaded.HotkeyKey, "Hotkey-Taste");
        Equal(false, loaded.ClipSoundEnabled, "Clip-Sound");
        Equal(12, loaded.ClipSoundVolume, "Clip-Sound-Lautstärke");
        Equal(@"C:\tmp\pop.wav", loaded.ClipSoundPath, "Clip-Sound-Datei");
        Equal(true, loaded.OverlayEnabled, "Overlay");
        Equal("Gespeichert!", loaded.OverlayText, "Overlay-Text");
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
        Equal(2, loaded.Video.MonitorIndices.Count, "Clone ist unabhängig");

        File.WriteAllText(AppPaths.SettingsFile, "{ kaputt");
        var fallback = AppSettings.Load();
        Equal(300, fallback.ClipLengthSeconds, "Defekte Einstellungen fallen auf Standard zurück");
        Check(File.Exists(AppPaths.SettingsFile + ".defekt"), "Defekte Einstellungen werden gesichert");
        try { File.Delete(AppPaths.SettingsFile + ".defekt"); } catch { /* egal */ }
        def.Save();
        return Task.CompletedTask;
    }

    private static Task TestQualityAdvisor()
    {
        double space = QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.SpaceSaving, 8, 1920, 1080, 60);
        double balanced = QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.Balanced, 8, 1920, 1080, 60);
        double high = QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.High, 8, 1920, 1080, 60);
        Check(space < balanced && balanced < high, $"Presets müssen aufsteigend sein ({space}/{balanced}/{high})");
        Equal(8.0, QualityAdvisor.GetBitrateMbps(VideoCodecKind.H264, QualityPreset.Custom, 8, 1920, 1080, 60), "Custom-Bitrate");
        double hevc = QualityAdvisor.GetBitrateMbps(VideoCodecKind.Hevc, QualityPreset.Balanced, 8, 1920, 1080, 60);
        double av1 = QualityAdvisor.GetBitrateMbps(VideoCodecKind.Av1, QualityPreset.Balanced, 8, 1920, 1080, 60);
        Check(av1 < hevc && hevc < balanced, $"AV1 < HEVC < H.264 bei gleicher Stufe ({av1}/{hevc}/{balanced})");

        var green = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Green, green.Rating, "Ausgewogen 1080p60 HEVC ist grün");
        var redLow = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, 0.5, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Red, redLow.Rating, "0,5 Mbit/s 1080p60 ist rot");
        var redHigh = QualityAdvisor.Evaluate(VideoCodecKind.H264, 1920, 1080, 60, 60, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Red, redHigh.Rating, "60 Mbit/s H.264 1080p60 ist rot");
        var yellow = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, 3.5, 128, AudioCodecKind.Opus, 300, 1);
        Equal(QualityRating.Yellow, yellow.Rating, "3,5 Mbit/s HEVC 1080p60 ist gelb");

        Check(green.GbPerMinute > 0 && green.EstimatedRamMb > 150, "GB/Min und RAM-Schätzung müssen positiv sein");
        var longer = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Opus, 600, 1);
        Check(longer.EstimatedRamMb > green.EstimatedRamMb + 250, "RAM-Schätzung wächst mit der Clip-Länge");
        var twoTracks = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Opus, 300, 2);
        Check(twoTracks.EstimatedRamMb > green.EstimatedRamMb + 200, "RAM-Schätzung wächst mit der Monitoranzahl");
        Console.WriteLine($"       HEVC ausgewogen 1080p60: {hevc:0.0} Mbit/s, {green.GbPerMinute:0.00} GB/Min, Puffer {green.EstimatedRamMb:0} MB, 2 Monitore {twoTracks.EstimatedRamMb:0} MB");
        var flac = QualityAdvisor.Evaluate(VideoCodecKind.Hevc, 1920, 1080, 60, hevc, 128, AudioCodecKind.Flac, 300, 1);
        Check(flac.TotalBitrateMbps > green.TotalBitrateMbps, "FLAC schlägt in der Gesamtbitrate zu Buche");
        return Task.CompletedTask;
    }

    private static Task TestNaming()
    {
        var local = new DateTimeOffset(2026, 12, 25, 21, 5, 9, TimeSpan.FromHours(1));
        string file = ClipNaming.BuildFileName(local, "Hauptmonitor + Monitor 2", "a1b2c3d4e5f6");
        Equal("2026-12-25_21-05-09_Hauptmonitor_+_Monitor_2_a1b2c3d4.mkv", file, "Dateiname");
        Check(ClipNaming.SanitizeTitle("  Valorant: / Ranked?  ").IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "Titel darf keine ungültigen Zeichen enthalten");
        Equal("Valorant_Ranked", ClipNaming.SanitizeTitle("Valorant: / Ranked?"), "Titel-Bereinigung");
        Equal("Hauptmonitor", ClipNaming.BuildMonitorTitle(["Hauptmonitor"]), "Auto-Titel ein Monitor");
        Equal("Hauptmonitor + Monitor 2", ClipNaming.BuildMonitorTitle(["Monitor 2", "Hauptmonitor"]), "Auto-Titel zwei Monitore (sortiert)");
        Equal("Monitor 2 + Monitor 3", ClipNaming.BuildMonitorTitle(["Monitor 3", "Monitor 2"]), "Auto-Titel ohne Hauptmonitor");
        Equal("Audio", ClipNaming.BuildMonitorTitle([]), "Auto-Titel ohne Video");

        string dir = Path.Combine(_testRoot, "naming");
        Directory.CreateDirectory(dir);
        string f1 = Path.Combine(dir, file);
        File.WriteAllText(f1, "x");
        string f2 = ClipNaming.GetUniqueFilePath(dir, file);
        Equal("2026-12-25_21-05-09_Hauptmonitor_+_Monitor_2_a1b2c3d4_2.mkv", Path.GetFileName(f2), "Kollisionsname");
        File.WriteAllText(f1, "y");
        File.WriteAllText(f2, "y");
        string f3 = ClipNaming.GetUniqueFilePath(dir, file);
        Equal("2026-12-25_21-05-09_Hauptmonitor_+_Monitor_2_a1b2c3d4_3.mkv", Path.GetFileName(f3), "Dritter Kollisionsname");
        return Task.CompletedTask;
    }

    private static Task TestEncoders()
    {
        var available = EncoderDetector.GetAvailable(_ffmpeg, forceRefresh: true);
        Check(available.Count > 0, "Keine Encoder gefunden");
        string names = string.Join(", ", available.Select(a => a.Name));
        Check(available.Any(a => a.Name == "libx264" && !a.Hardware), "libx264 (Software) muss verfügbar sein: " + names);
        Check(available.Any(a => a.Name == "libx265" && !a.Hardware), "libx265 (Software) muss verfügbar sein: " + names);
        Check(EncoderDetector.TestEncoder(_ffmpeg, "libx264"), "Encoder-Test libx264");

        var h264 = EncoderDetector.Resolve(_ffmpeg, VideoCodecKind.H264, EncoderMode.Software);
        Equal("libx264", h264.Name, "H.264 Software-Encoder");
        Equal(false, h264.Hardware, "H.264 Software ist kein Hardware-Encoder");
        var hevcSw = EncoderDetector.Resolve(_ffmpeg, VideoCodecKind.Hevc, EncoderMode.Software);
        Check(hevcSw.Name is "libx265", "HEVC Software-Encoder: " + hevcSw.Name);
        var auto = EncoderDetector.Resolve(_ffmpeg, VideoCodecKind.H264, EncoderMode.Auto);
        Check(!string.IsNullOrWhiteSpace(auto.Name) && !string.IsNullOrWhiteSpace(auto.DisplayName), "Auto-Encoder H.264");
        Console.WriteLine("       verfügbar: " + names);
        Console.WriteLine($"       H.264 Auto → {auto.DisplayName} ({(auto.Hardware ? "Hardware" : "Software")})");
        return Task.CompletedTask;
    }

    private static Task TestMonitors()
    {
        var monitors = DxgiMonitorEnumerator.GetMonitors();
        Check(monitors.Count >= 1, "Mindestens ein Monitor erwartet");
        Check(monitors.All(m => m.Width > 0 && m.Height > 0), "Monitore brauchen eine Auflösung");
        Check(monitors.Any(m => m.IsPrimary), "Ein Monitor muss als Hauptmonitor markiert sein");
        Check(monitors.All(m => !string.IsNullOrWhiteSpace(m.Label)), "Monitore brauchen ein Label");
        foreach (var m in monitors) Console.WriteLine($"       {m.Index}: {m.Label} {m.Width}×{m.Height}{(m.IsPrimary ? " (primär)" : "")}");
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
        Equal(2, both.Entries.Count, "Nur Clips\\ + Edits\\ zählen");
        Equal(1, both.ClipsCount, "Clips-Anzahl");
        Equal(1, both.EditsCount, "Edits-Anzahl");
        Check(both.Entries.All(e => !e.RelativePath.Contains("Top Clips") && !e.RelativePath.Contains("editor") && !e.RelativePath.Contains("Imported")),
            "Top Clips/editor/Imported dürfen nicht im Bestand auftauchen");
        var clipEntry = both.Entries.Single(e => e.SourceKind == "clips");
        Equal("Valorant", clipEntry.Title, "Titel-Fallback aus Ordner");
        Check(clipEntry.SourceId.StartsWith("medal-file-"), "Stabile Datei-ID ohne clips.json");
        Check(clipEntry.RecordedAtLocal.Year == 2026 && clipEntry.RecordedAtLocal.Month == 12 && clipEntry.RecordedAtLocal.Day == 25, "Zeit-Fallback aus Dateinamen: " + clipEntry.RecordedAtLocal);

        var clipsOnly = MedalInventoryScanner.Scan(root, includeClips: true, includeEdits: false, clipsJsonPath: null);
        Equal(1, clipsOnly.Entries.Count, "Nur Clips");
        var editsOnly = MedalInventoryScanner.Scan(root, includeClips: false, includeEdits: true, clipsJsonPath: null);
        Equal(1, editsOnly.Entries.Count, "Nur Edits");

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
            "GameTitle": "Gelöschter Clip",
            "FilePath": "D:\\Medal\\Clips\\Weg\\fehlt.mp4"
          }
        }
        """);
        var withMeta = MedalInventoryScanner.Scan(root, true, true, json);
        var matched = withMeta.Entries.Single(e => e.SourceKind == "clips");
        Equal("11111111-2222-3333-4444-555555555555", matched.SourceId, "Medal-UUID als stabile Source-ID");
        Equal("Valorant Ranked", matched.Title, "Titel aus clips.json");
        Equal("clip-abc", matched.MedalClipId ?? "", "clipID aus clips.json");
        Check(matched.FromMetadata, "Eintrag stammt aus Metadaten (Pfad veraltet, Dateiname-Abgleich)");
        Check(withMeta.MetadataWithoutFile >= 1, "Metadaten ohne Datei werden gezählt");
        Equal(2, withMeta.Entries.Count, "Nur vorhandene Dateien zählen");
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
                if (_errors.TryDequeue(out var err)) throw new TestFailure($"{what}: Clip-Finalisierung fehlgeschlagen: {err}");
                int remaining = (int)Math.Max(10, (timeoutSeconds - sw.Elapsed.TotalSeconds) * 1000);
                await _signal.WaitAsync(remaining);
            }
            throw new TestFailure($"{what}: Timeout – kein ClipFinalized nach {timeoutSeconds}s");
        }
    }

    private static async Task TestReplayVideoAudioMaster()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        Check(lib.GetAll().Count == 0, "Bibliothek sollte zu Beginn leer sein");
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
        engine.Notice += n => Console.WriteLine($"       Hinweis ({n.Level}): {n.Message}");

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
        Console.WriteLine($"       Start (Encoder-Erkennung + Video-Track) in {sw.ElapsedMilliseconds} ms");
        var st0 = engine.GetLiveStatus();
        Check(st0.IsRunning && !st0.IsContinuous, "Replay muss laufen");
        Equal(1, st0.VideoTrackCount, "Video-Track-Anzahl");

        await Task.Delay(2200);
        var st1 = engine.GetLiveStatus();
        await Task.Delay(4200);
        var st2 = engine.GetLiveStatus();
        Console.WriteLine($"       t≈2s: RAM {st1.RamBytes / 1048576.0:0} MB / Puffer {st1.CurrentClipElapsedFrames / Sr:0.0}s, t≈6s: RAM {st2.RamBytes / 1048576.0:0} MB / Puffer {st2.CurrentClipElapsedFrames / Sr:0.0}s, videoTracks={st2.VideoTrackCount}");
        Check(st2.RecordedFrames > 5 * Sr, $"Nach ~6s müssen >5s aufgenommen sein (tatsächlich {st2.RecordedFrames / Sr:0.0}s)");
        Check(st2.RamBytes > 2 * 1024 * 1024, "RAM-Puffer (Audio + Video) muss Speicher belegen");
        Check(st2.CurrentClipElapsedFrames <= 5 * Sr + Sr * 0.5, "Puffer darf die konfigurierte Clip-Länge nicht deutlich überschreiten");
        Check(st2.VideoTrackCount == 1, "Video-Track muss laufen");
        Check(!Directory.GetFiles(lib.ClipsDir, "*.mkv").Any(), "Während des Replay-Puffers darf keine MKV auf der Platte liegen");

        // Clip-Sound-Stummschaltung (wie beim F9 im Host) – darf die laufende Aufnahme nicht stören.
        engine.SuppressPcCapture(0.5);

        bool requested = engine.SaveReplayClipNow();
        Check(requested, "F9/SaveReplayClipNow muss einen Clip anfordern");
        var res = await waiter.NextAsync(40, "Replay");
        Console.WriteLine($"       Clip: {Path.GetFileName(res.MkvPath)} | {res.DurationSeconds:0.00}s | {res.SizeBytes / 1048576.0:0.0} MB | Video {res.VideoTrackCount} | Audio {res.AudioTrackCount} | Titel '{res.Title}' | Monitore '{res.Monitors}'");

        Check(File.Exists(res.MkvPath), "Master-MKV muss existieren");
        Equal(lib.ClipsDir, Path.GetDirectoryName(res.MkvPath), "MKV muss direkt im clips-Ordner liegen");
        Equal("replay", res.Mode, "Modus");
        Equal("clipstudio", res.Source, "Quelle");
        Equal(1, res.VideoTrackCount, "Video-Spuren");
        Equal(4, res.AudioTrackCount, "Audio-Spuren (Mix, Mikrofon, Discord, PC)");
        Check(res.DurationSeconds >= 4.5 && res.DurationSeconds <= 9.5, $"Clip-Dauer plausibel (5s + bis zu 1 GOP): {res.DurationSeconds:0.00}s");
        Equal(new FileInfo(res.MkvPath).Length, res.SizeBytes, "Größe");
        Check(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(res.MkvPath), @"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}_.+_[0-9a-z]{4,8}\.mkv$"),
            "Dateiname folgt Schema JJJJ-MM-TT_HH-MM-SS_Titel_kurzID.mkv: " + Path.GetFileName(res.MkvPath));
        Check(!string.IsNullOrWhiteSpace(res.Monitors), "Monitore im Ergebnis");
        string expectedTitle = ClipNaming.BuildMonitorTitle(res.Monitors.Split('+', StringSplitOptions.TrimEntries));
        Equal(expectedTitle, res.Title, "Auto-Titel = Quellmonitore");

        // Aufnahme läuft weiter (Puffer wurde nicht gestoppt)
        Check(engine.GetLiveStatus().IsRunning, "Replay muss nach F9 weiterlaufen");
        await Task.Delay(1200);
        Check(engine.GetLiveStatus().RecordedFrames > st2.RecordedFrames + 0.7 * Sr, "Zeitlinie läuft nach F9 weiter");
        await engine.StopAsync();
        Check(!engine.GetLiveStatus().IsRunning, "Engine muss nach Stop gestoppt sein");

        // Arbeitsordner der Session muss nach Stop aufgeräumt sein
        Check(Directory.Exists(AppPaths.WorkRoot) && Directory.GetDirectories(AppPaths.WorkRoot).Length == 0, "cache\\work muss nach dem Stopp leer sein");
        Check(Directory.GetFiles(lib.ClipsDir).Length == 1, "Genau eine Master-MKV im clips-Ordner (keine Sidecars/Unterordner)");
        Equal(0, Directory.GetDirectories(lib.ClipsDir).Length, "Flache Bibliothek ohne Unterordner");

        // ffprobe direkt: Streams, Codecs, Tags
        var probe = await MkvProbe.ProbeAsync(_ffprobe, res.MkvPath);
        Check(probe != null, "ffprobe muss die MKV lesen können");
        Equal(res.Id, probe!.Id, "CLIPSTUDIO_ID");
        Equal(res.Title, probe.Title, "Titel-Tag");
        Equal("replay", probe.Mode, "CLIPSTUDIO_MODE");
        Equal("clipstudio", probe.Source, "CLIPSTUDIO_SOURCE");
        Equal(res.Monitors, probe.Monitors, "CLIPSTUDIO_MONITORS");
        Equal(1, probe.VideoTracks, "Video-Streams");
        Equal(4, probe.AudioTracks, "Audio-Streams");
        Equal("hevc", probe.VideoCodec, "Video-Codec (HEVC Auto/AMF)");
        Equal("opus", probe.AudioCodec, "Audio-Codec (Opus)");
        Equal("Hauptmonitor", probe.GetVideoTitleList().Single(), "Video-Titel");
        Equal("Mix,Mikrofon,Discord,PC-Audio", string.Join(",", probe.GetAudioTitleList()), "Audio-Titel");
        Check(Math.Abs(probe.Fps - 60) < 0.6, "60 fps erwartet: " + probe.Fps);
        Check(probe.Width >= 1280 && probe.Height >= 720, $"Auflösung: {probe.Width}×{probe.Height}");
        var rawTags = JsonDocument.Parse(probe.ExtraJson).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
        Check(rawTags.TryGetValue("CLIPSTUDIO_SCHEMA", out var schemaTag) && schemaTag == "1", "CLIPSTUDIO_SCHEMA=1-Tag fehlt: " + string.Join(",", rawTags.Keys.Take(20)));
        Check(rawTags.ContainsKey("CLIPSTUDIO_DURATION"), "CLIPSTUDIO_DURATION-Tag fehlt");
        Check(rawTags.ContainsKey("RECORDED_AT"), "RECORDED_AT-Tag fehlt");
        Check(rawTags.TryGetValue("CLIPSTUDIO_ENCODER", out var encTag) && encTag.Length > 0 && encTag != "none", "CLIPSTUDIO_ENCODER-Tag fehlt");
        Check(rawTags.TryGetValue("CLIPSTUDIO_VIDEO", out var vTag) && System.Text.RegularExpressions.Regex.IsMatch(vTag, @"^\S+ \d+x\d+@60$"), "CLIPSTUDIO_VIDEO-Tag: " + vTag);
        Check(rawTags.TryGetValue("CLIPSTUDIO_AUDIO", out var aTag) && aTag == "opus", "CLIPSTUDIO_AUDIO-Tag: " + aTag);
        Check(rawTags.TryGetValue("CLIPSTUDIO_AUDIO_TRACKS", out var atTag) && atTag == "4", "CLIPSTUDIO_AUDIO_TRACKS-Tag: " + atTag);
        Check(rawTags.ContainsKey("CLIPSTUDIO_VIDEO_BITRATE"), "CLIPSTUDIO_VIDEO_BITRATE-Tag fehlt");
        Check(rawTags.TryGetValue("RECORDED_AT_LOCAL", out var recLocal) && recLocal.Length > 10, "RECORDED_AT_LOCAL-Tag fehlt");
        Equal(res.StartedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            probe.RecordedAtUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), "RECORDED_AT entspricht StartedAt");

        // library.db: Sync findet die MKV, Eintrag kommt aus den Tags
        var sync = await lib.SyncAsync();
        Equal(1, sync.TotalFiles, "Sync-Dateien");
        Equal(1, sync.Probed, "Sync neu gelesen");
        Equal(0, sync.Errors, "Sync-Fehler");
        var listed = lib.GetAll();
        Equal(1, listed.Count, "Bibliothekseinträge");
        var c = listed[0];
        Equal(res.Id, c.Id, "Bibliotheks-ID");
        Equal(res.Title, c.Title, "Bibliothekstitel");
        Equal("replay", c.Mode, "Bibliotheks-Modus");
        Equal(1, c.VideoTracks, "Bibliotheks-Videospuren");
        Equal(4, c.AudioTracks, "Bibliotheks-Audiospuren");
        Equal("H.265 / HEVC", c.VideoCodec == "hevc" ? "H.265 / HEVC" : c.VideoCodec, "Codec normalisiert");
        Equal(Path.Combine(lib.ClipsDir, c.FileName), c.FilePath, "FilePath");
        Check(c.ResolutionLabel.Contains("60 fps"), "ResolutionLabel: " + c.ResolutionLabel);

        // Zweiter Sync: unverändert → kein erneutes ffprobe
        var sync2 = await lib.SyncAsync();
        Equal(1, sync2.Unchanged, "Unveränderte Datei");
        Equal(0, sync2.Probed, "Kein erneutes Einlesen");

        _mainClipId = res.Id;
        _mainClipPath = res.MkvPath;
        _mainClipMonitors = res.Monitors;
    }

    private static async Task TestLibraryRebuildAndRename()
    {
        Check(!string.IsNullOrEmpty(_mainClipId), "Replay-Test muss zuerst laufen");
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
        Equal(0, fresh.GetAll().Count, "Nach Löschen der library.db ist die Bibliothek leer");
        var rebuilt = await fresh.RebuildAsync();
        Equal(1, rebuilt.Probed, "Rebuild liest die MKV");
        var clip = fresh.GetAll().Single();
        Equal(_mainClipId, clip.Id, "ID nach Neuaufbau (aus MKV-Tag)");
        Equal("Hauptmonitor", clip.Title, "Titel nach Neuaufbau");
        Equal(_mainClipMonitors, clip.Monitors, "Monitore nach Neuaufbau");
        Equal("replay", clip.Mode, "Modus nach Neuaufbau");
        Equal(1, clip.VideoTracks, "Videospuren nach Neuaufbau");
        Equal(4, clip.AudioTracks, "Audiospuren nach Neuaufbau");
        Equal("Mix,Mikrofon,Discord,PC-Audio", string.Join(",", clip.GetAudioTitleList()), "Audio-Titel nach Neuaufbau");
        Equal(DateTimeOffset.UtcNow.Year, clip.RecordedAtLocal.Year, "Aufnahmezeit aus Tag");

        // 2) Datei frei umbenennen/verschieben → Sync findet sie über die ID wieder
        string oldPath = Path.Combine(fresh.ClipsDir, clip.FileName);
        string movedName = "frei_umbenannt.mkv";
        string movedPath = Path.Combine(fresh.ClipsDir, movedName);
        File.Move(oldPath, movedPath);
        var syncMoved = await fresh.SyncAsync();
        Equal(1, syncMoved.Probed, "Umbenannte Datei wird neu gelesen");
        Equal(0, syncMoved.Removed, "Umbenennung wird in-place aktualisiert (nichts geht verloren)");
        Equal(1, fresh.GetAll().Count, "Kein Duplikat nach Umbenennung");
        var moved = fresh.GetAll().Single();
        Equal(_mainClipId, moved.Id, "ID bleibt bei freier Umbenennung");
        Equal(movedName, moved.FileName, "Neuer Dateiname");
        Equal("Hauptmonitor", moved.Title, "Titel bleibt");

        // 3) Externe MKV ohne CLIPSTUDIO_ID → Fallback-ID, Quelle "external"
        string extPath = Path.Combine(fresh.ClipsDir, "Fremder Clip.mkv");
        await RunFfmpegAsync(new[]
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
            "-f", "lavfi", "-i", "testsrc=size=320x180:rate=30",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "96k", "-f", "matroska", extPath
        }, "Test-MKV erzeugen");
        var ext = await fresh.ProbeFileAsync(extPath);
        Check(ext != null, "Externe MKV muss lesbar sein");
        Check(ext!.Id.StartsWith("ext-"), "Fallback-ID für externe MKV: " + ext.Id);
        Equal("external", ext.Source, "Quelle extern");
        Equal("Fremder Clip", ext.Title, "Titel aus Dateiname");
        Equal("external", ext.Mode, "Modus extern");
        Equal(1, ext.VideoTracks, "Externe MKV Videospuren");
        Equal(1, ext.AudioTracks, "Externe MKV Audiospuren");

        // 4) Titel ändern: Tag + Dateiname, ID bleibt
        var renamed = await fresh.RetagAndRenameAsync(moved, "Mein neuer Titel");
        Equal(_mainClipId, renamed.Id, "ID bleibt beim Umbenennen");
        Equal("Mein neuer Titel", renamed.Title, "Neuer Titel");
        Check(renamed.FileName.Contains("Mein_neuer_Titel"), "Neuer Dateiname enthält den Titel: " + renamed.FileName);
        Check(renamed.FileName.StartsWith(renamed.RecordedAtLocal.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)), "Neuer Dateiname beginnt mit Zeitstempel");
        Check(File.Exists(renamed.FilePath), "Neue Datei existiert");
        Check(!File.Exists(movedPath), "Alte Datei wurde umbenannt");
        Equal(2, fresh.GetAll().Count, "Bibliothek enthält weiterhin 2 Clips (kein Duplikat)");
        var reparsed = await MkvProbe.ProbeAsync(_ffprobe, renamed.FilePath);
        Equal("Mein neuer Titel", reparsed!.Title, "Titel-Tag in der MKV aktualisiert");
        Check(reparsed.GetAudioTitleList().SequenceEqual(["Mix", "Mikrofon", "Discord", "PC-Audio"]), "Spuren bleiben nach Retag erhalten");
        Check(reparsed.DurationSeconds > 4.5, "Dauer bleibt nach Retag erhalten");

        _mainClipPath = renamed.FilePath;
    }

    private static void SqliteConnectionPoolShim()
    {
        try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { /* egal */ }
    }

    private static async Task TestExport()
    {
        var lib = new LibraryService(_dataDir, _ffmpeg, _ffprobe);
        var clip = lib.GetById(_mainClipId) ?? throw new TestFailure("Hauptclip fehlt in der Bibliothek");
        clip.FilePath = Path.Combine(lib.ClipsDir, clip.FileName);
        string hashBefore = Sha256(clip.FilePath);
        var fiBefore = new FileInfo(clip.FilePath);
        long sizeBefore = fiBefore.Length;
        int clipCountBefore = Directory.GetFiles(lib.ClipsDir, "*.mkv").Length;
        string outDir = Path.Combine(_testRoot, "export");
        Directory.CreateDirectory(outDir);

        var titles = clip.GetAudioTitleList();
        Equal("Mix,Mikrofon,Discord,PC-Audio", string.Join(",", titles), "Audio-Titel im Master");
        var tracks = new List<ExportAudioTrack>
        {
            new() { StreamIndex = 1, Title = "Mikrofon", Enabled = false, Gain = 0 },
            new() { StreamIndex = 2, Title = "Discord", Enabled = true, Gain = 1.0 },
            new() { StreamIndex = 3, Title = "PC-Audio", Enabled = true, Gain = 0.8 }
        };

        // MP4: Video-Copy + AAC, eine Videospur
        string mp4 = await ExportService.ExportAsync(_ffmpeg, clip.FilePath, clip.Title, clip.RecordedAtLocal, clip.Id,
            new ExportOptions { OutputDirectory = outDir, Format = ExportFormat.Mp4, VideoTrackIndex = 0, AllVideoTracks = false, AudioTracks = tracks, AudioBitrateKbps = 192 });
        Check(File.Exists(mp4), "MP4-Export existiert");
        Equal(".mp4", Path.GetExtension(mp4), "MP4-Endung");
        var mp4Streams = await ProbeStreamsAsync(mp4);
        Equal(1, mp4Streams.Count(s => s.Type == "video"), "MP4: genau eine Videospur");
        Equal("hevc", mp4Streams.First(s => s.Type == "video").Codec, "MP4: Video wird kopiert (HEVC)");
        Equal(1, mp4Streams.Count(s => s.Type == "audio"), "MP4: genau eine Audiospur");
        Equal("aac", mp4Streams.First(s => s.Type == "audio").Codec, "MP4: AAC-Audio");
        Check(new FileInfo(mp4).Length > 100_000, "MP4-Größe plausibel: " + new FileInfo(mp4).Length);
        Console.WriteLine($"       MP4: {Path.GetFileName(mp4)} ({new FileInfo(mp4).Length / 1048576.0:0.0} MB)");

        // MKV: Video-Copy (alle Videospuren) + Opus
        string mkv = await ExportService.ExportAsync(_ffmpeg, clip.FilePath, clip.Title, clip.RecordedAtLocal, clip.Id,
            new ExportOptions { OutputDirectory = outDir, Format = ExportFormat.Mkv, VideoTrackIndex = 0, AllVideoTracks = true, AudioTracks = tracks, AudioBitrateKbps = 128 });
        Check(File.Exists(mkv), "MKV-Export existiert");
        Equal(".mkv", Path.GetExtension(mkv), "MKV-Endung");
        var mkvStreams = await ProbeStreamsAsync(mkv);
        Equal(1, mkvStreams.Count(s => s.Type == "video"), "MKV-Export: eine Videospur (Quelle hat eine)");
        Equal("hevc", mkvStreams.First(s => s.Type == "video").Codec, "MKV-Export: Video-Copy");
        Equal("opus", mkvStreams.First(s => s.Type == "audio").Codec, "MKV-Export: Opus-Audio");
        Check(new FileInfo(mkv).Length > 100_000, "MKV-Größe plausibel");

        // Export mit nur einer deaktivierten Spur → Fehler, kein kaputter Export
        bool failed = false;
        try
        {
            await ExportService.ExportAsync(_ffmpeg, clip.FilePath, clip.Title, clip.RecordedAtLocal, clip.Id,
                new ExportOptions { OutputDirectory = outDir, Format = ExportFormat.Mp4, AudioTracks = [new ExportAudioTrack { StreamIndex = 1, Title = "Mikrofon", Enabled = false, Gain = 0 }] });
        }
        catch { failed = true; }
        Check(failed, "Export ohne aktive Audiospur muss fehlschlagen");

        // Master bleibt unangetastet
        Equal(hashBefore, Sha256(clip.FilePath), "Master-MKV unverändert (Hash)");
        Equal(sizeBefore, new FileInfo(clip.FilePath).Length, "Master-MKV unverändert (Größe)");
        Equal(clipCountBefore, Directory.GetFiles(lib.ClipsDir, "*.mkv").Length, "Export legt keine Datei in der Bibliothek ab");
        Equal(2, Directory.GetFiles(outDir).Length, "Genau zwei Exportdateien im Zielordner");
        var names = lib.GetAll().Select(c => c.FileName).OrderBy(n => n).ToArray();
        Check(names.Length == 2, "Bibliothek unverändert (2 Clips)");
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
        Check(st.IsRunning && st.IsContinuous, "Daueraufnahme muss laufen");
        Equal(0, st.VideoTrackCount, "Video aus");
        await Task.Delay(4300);
        var st2 = engine.GetLiveStatus();
        Check(st2.RecordedFrames > 3.8 * Sr, "Daueraufnahme zeichnet auf: " + st2.RecordedFrames / Sr);
        ramAtStart = st2.RamBytes;
        Check(ramAtStart < 50L * 1024 * 1024, $"Daueraufnahme darf Audio nicht im RAM puffern (RAM {ramAtStart / 1048576.0:0.0} MB)");
        Check(!engine.SaveReplayClipNow(), "F9/SaveReplayClipNow ist in der Daueraufnahme deaktiviert");
        Check(!Directory.GetFiles(lib.ClipsDir, "*.mkv").Any(f => f.Contains("_Audio_")), "Während der Daueraufnahme entsteht keine Zwischen-MKV");

        await engine.StopAsync();
        // StopAsync wartet auf die Finalisierung → Event ist bereits ausgelöst
        Check(waiter.TryTake(out var res), "Daueraufnahme muss beim Stopp genau einen Clip liefern");
        Check(res != null, "Clip-Ergebnis vorhanden");
        Console.WriteLine($"       Daueraufnahme-Clip: {Path.GetFileName(res!.MkvPath)} | {res.DurationSeconds:0.00}s | Audio {res.AudioTrackCount} | Modus {res.Mode}");
        Equal("continuous", res.Mode, "Modus der Daueraufnahme");
        Equal("Audio", res.Title, "Titel ohne Video");
        Equal(0, res.VideoTrackCount, "Keine Videospur");
        Equal(4, res.AudioTrackCount, "Vier Audiospuren");
        Check(res.DurationSeconds >= 3.5 && res.DurationSeconds <= 6.5, "Dauer entspricht der Aufnahmezeit: " + res.DurationSeconds);
        Check(!waiter.TryTake(out _), "Genau ein Clip pro Session");
        Equal(0, Directory.GetDirectories(AppPaths.WorkRoot).Length, "Arbeitsordner nach Daueraufnahme aufgeräumt");
        Check(Directory.Exists(Path.GetDirectoryName(res.MkvPath)) && res.MkvPath.StartsWith(lib.ClipsDir, StringComparison.OrdinalIgnoreCase), "MKV liegt im clips-Ordner");

        var probe = await MkvProbe.ProbeAsync(_ffprobe, res.MkvPath);
        Equal("continuous", probe!.Mode, "CLIPSTUDIO_MODE=continuous");
        Equal(4, probe.AudioTracks, "Audio-Streams");
        Equal("Mix,Mikrofon,Discord,PC-Audio", string.Join(",", probe.GetAudioTitleList()), "Audio-Titel");
        var sync = await lib.SyncAsync();
        Equal(before + 1, lib.GetAll().Count, "Daueraufnahme-Clip in der Bibliothek");
        Check(sync.Probed >= 1, "Neue MKV wird eingelesen");
    }

    private static async Task TestMedalImport()
    {
        string medalRoot = @"C:\Medal";
        string clipsDir = Path.Combine(medalRoot, "Clips");
        if (!Directory.Exists(clipsDir)) throw new SkipException(@"C:\Medal\Clips nicht vorhanden – Medal-Integrationstest übersprungen.");

        string data = Path.Combine(_testRoot, "medaldata");
        var lib = new LibraryService(data, _ffmpeg, _ffprobe);
        var inv = MedalInventoryScanner.Scan(medalRoot, includeClips: true, includeEdits: false, clipsJsonPath: null);
        Check(inv.Entries.Count > 0, "Medal-Bestand darf nicht leer sein");
        Check(inv.Entries.All(e => e.RelativePath.StartsWith("Clips", StringComparison.OrdinalIgnoreCase)), "Nur Clips\\-Einträge");
        Console.WriteLine($"       Medal-Bestand: {inv.Entries.Count} Clips, {inv.ClipsBytes / 1073741824.0:0.00} GB, clips.json={(inv.ClipsJsonFound ? "ja" : "nein")}");

        var small = inv.Entries.Where(e => e.SizeBytes < 30_000_000).OrderBy(e => e.SizeBytes).ToList();
        if (small.Count < 2) throw new SkipException("Zu wenige kleine Medal-Clips für den Importtest.");
        var e0 = small[0];
        var e1 = small[1];
        long e0Size = new FileInfo(e0.FilePath).Length;
        long e1Size = new FileInfo(e1.FilePath).Length;

        // 1) Remux (Original behalten)
        var r1 = await MedalImportService.ImportOneAsync(e0, new MedalImportOptions { Compress = false }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, r1.Status, "Remux-Import: " + r1.Message);
        var c0 = r1.Clip!;
        Equal(e0.SourceId, c0.MedalSourceId ?? "", "MEDAL_SOURCE_ID (Remux)");
        Equal("medal", c0.Source, "Quelle medal (Remux)");
        Equal("import", c0.Mode, "Modus import (Remux)");
        Equal(1, c0.VideoTracks, "Videospuren (Remux)");
        Check(c0.AudioTracks >= 1, "Audiospuren (Remux)");
        Equal(e0.FileName, c0.OriginalFileName ?? "", "Originaldateiname als Tag");
        Equal(e0.Title, c0.Title, "Titel von Medal übernommen");
        Check(c0.FileName.Contains(ClipNaming.SanitizeTitle(e0.Title)), "Dateiname enthält Medal-Titel: " + c0.FileName);
        Check(c0.FilePath.StartsWith(lib.ClipsDir, StringComparison.OrdinalIgnoreCase), "Import liegt im clips-Ordner");
        Check(File.Exists(e0.FilePath) && new FileInfo(e0.FilePath).Length == e0Size, "Medal-Original bleibt unangetastet");
        var probed0 = await MkvProbe.ProbeAsync(_ffprobe, c0.FilePath);
        Equal(e0.SourceId, probed0!.MedalSourceId ?? "", "MEDAL_SOURCE_ID in MKV-Tags");
        Equal("medal", probed0.Source, "CLIPSTUDIO_SOURCE=medal");
        Console.WriteLine($"       Remux: {Path.GetFileName(c0.FilePath)} ({c0.SizeBytes / 1048576.0:0.0} MB, Original {e0Size / 1048576.0:0.0} MB)");

        // 2) Erneuter Import desselben Clips → übersprungen, kein Duplikat
        var r2 = await MedalImportService.ImportOneAsync(e0, new MedalImportOptions { Compress = true, Codec = VideoCodecKind.H264, Preset = QualityPreset.SpaceSaving }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Skipped, r2.Status, "Doppelter Import wird übersprungen");
        Equal(1, lib.GetAll().Count(c => c.MedalSourceId == e0.SourceId), "Kein Duplikat in der Bibliothek");

        // 3) Komprimieren (Software-H.264, 720p, 30 fps – schnell & unabhängig von GPU)
        var sw = Stopwatch.StartNew();
        var r3 = await MedalImportService.ImportOneAsync(e1, new MedalImportOptions
        {
            Compress = true, Codec = VideoCodecKind.H264, EncoderMode = EncoderMode.Software, Preset = QualityPreset.SpaceSaving,
            TargetHeight = 720, FpsMode = 30, AudioBitrateKbps = 128
        }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, r3.Status, "Komprimierter Import: " + r3.Message);
        var c1 = r3.Clip!;
        Equal(1280, c1.Width, "Breite nach Downscale");
        Equal(720, c1.Height, "Höhe nach Downscale");
        Check(Math.Abs(c1.Fps - 30) < 0.6, "30 fps nach Import: " + c1.Fps);
        Equal(e1.SourceId, c1.MedalSourceId ?? "", "MEDAL_SOURCE_ID (Komprimiert)");
        Check(c1.SizeBytes < e1Size, $"Komprimierter Clip muss kleiner sein ({c1.SizeBytes / 1048576.0:0.00} MB < {e1Size / 1048576.0:0.00} MB)");
        Check(c1.Encoder.Contains("264") || c1.Encoder.Length > 0, "Encoder-Tag gesetzt: " + c1.Encoder);
        Check(File.Exists(e1.FilePath) && new FileInfo(e1.FilePath).Length == e1Size, "Zweites Medal-Original bleibt unangetastet");
        Console.WriteLine($"       Komprimiert in {sw.ElapsedMilliseconds} ms: {c1.SizeBytes / 1048576.0:0.00} MB (vorher {e1Size / 1048576.0:0.00} MB), {c1.ResolutionLabel}, {c1.Encoder}");

        // 4) Checkup: 2 von N vorhanden, Rest fehlt
        var rep = await MedalImportService.CheckAsync(inv, lib);
        Equal(inv.Entries.Count, rep.Expected, "Checkup erwartet alle Medal-Clips");
        Equal(2, rep.Found, "Checkup gefunden");
        Equal(rep.Expected - 2, rep.Missing, "Checkup fehlend");
        Equal(rep.Missing, rep.MissingEntries.Count, "Fehlende Einträge aufgelistet");
        Check(!rep.MissingEntries.Any(m => m.SourceId == e0.SourceId || m.SourceId == e1.SourceId), "Importierte Clips gelten nicht als fehlend");

        // 5) Fehlender Clip (Datei gelöscht) wird erkannt und lässt sich nachimportieren
        File.Delete(c0.FilePath);
        var sync = await lib.SyncAsync();
        Check(sync.Removed >= 1, "Gelöschte MKV wird aus der Bibliothek entfernt");
        var rep2 = await MedalImportService.CheckAsync(inv, lib);
        Equal(1, rep2.Found, "Checkup nach Verlust");
        Check(rep2.MissingEntries.Any(m => m.SourceId == e0.SourceId), "Verlorener Clip erscheint auf der Fehlt-Liste");
        var again = await MedalImportService.ImportOneAsync(e0, new MedalImportOptions { Compress = false }, lib, _ffmpeg, _ffprobe);
        Equal(MedalImportStatus.Imported, again.Status, "Nachimport des fehlenden Clips: " + again.Message);
        var rep3 = await MedalImportService.CheckAsync(inv, lib);
        Equal(2, rep3.Found, "Checkup nach Nachimport");
        Equal(1, lib.GetAll().Count(c => c.MedalSourceId == e0.SourceId), "Auch nach Nachimport kein Duplikat");
        Equal(2, Directory.GetFiles(lib.ClipsDir, "*.mkv").Length, "Genau zwei MKVs im Import-Ordner");
    }

    // ------------------------------------------------------------------ ffmpeg-Helfer

    private static async Task RunFfmpegAsync(string[] args, string what)
    {
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new TestFailure("FFmpeg konnte nicht gestartet werden.");
        string err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new TestFailure($"{what} fehlgeschlagen: {err[^Math.Min(600, err.Length)..]}");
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
        using var p = Process.Start(psi) ?? throw new TestFailure("ffprobe konnte nicht gestartet werden.");
        string json = await p.StandardOutput.ReadToEndAsync();
        string err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new TestFailure("ffprobe-Fehler: " + err);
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
