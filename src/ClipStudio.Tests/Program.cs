using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ClipStudio.Core;

namespace ClipStudio.Tests;

/// <summary>
/// Vollständig stille Integrationstests für den Rollpuffer (Replay):
/// - Synthetische Signale werden direkt in die AudioEngine eingespeist (keine Audioausgabe!).
/// - Ein kurzer passiver Echtzeit-Test prüft die WASAPI-Aufnahme, ohne selbst Ton abzuspielen.
/// </summary>
internal static class Program
{
    private const double Sr = 48000.0;
    private static string _testRoot = string.Empty;
    private static string _ffmpeg = string.Empty;
    private static string _ffprobe = string.Empty;
    private static int _failures;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool keep = args.Contains("--keep");
        _testRoot = Path.Combine(Path.GetTempPath(), "ClipStudioTests");
        try { if (Directory.Exists(_testRoot)) Directory.Delete(_testRoot, recursive: true); } catch { /* egal */ }
        Directory.CreateDirectory(_testRoot);

        try
        {
            _ffmpeg = FfmpegLocator.Find(true) ?? throw new InvalidOperationException("FFmpeg wurde nicht gefunden.");
            _ffprobe = Path.Combine(Path.GetDirectoryName(_ffmpeg)!, "ffprobe.exe");
            if (!File.Exists(_ffprobe)) _ffprobe = "ffprobe.exe";

            await RunTest("Replay: letzte 5 Sekunden speichern, Daueraufnahme läuft weiter", TestReplayLastFiveSeconds);
            await RunTest("Replay: kürzere Aufnahme als Puffergröße", TestReplayShortRecording);
            await RunTest("Replay: Discord startet später + Timeline", TestReplayLateDiscord);
            await RunTest("Echte WASAPI-Aufnahme + F9 (passiv, ohne eigene Töne)", TestRealCapturePassive);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FATAL: " + ex);
            _failures++;
        }
        finally
        {
            if (!keep)
            {
                try { Directory.Delete(_testRoot, recursive: true); } catch { /* egal */ }
            }
            else
            {
                Console.WriteLine("Testdateien behalten unter: " + _testRoot);
            }
        }

        Console.WriteLine(_failures == 0 ? "\nALLE TESTS BESTANDEN" : $"\n{_failures} TEST(S) FEHLGESCHLAGEN");
        return _failures == 0 ? 0 : 1;
    }

    private static async Task RunTest(string name, Func<Task> test)
    {
        Console.WriteLine($"\n=== {name} ===");
        try
        {
            await test();
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("  FEHLER: " + ex);
        }
        await Task.Delay(150);
    }

    private static void Check(bool condition, string message)
    {
        if (condition)
        {
            Console.WriteLine("  [OK] " + message);
        }
        else
        {
            _failures++;
            Console.WriteLine("  [FEHLER] " + message);
        }
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private static int CountResults(List<ClipResult> results)
    {
        lock (results) return results.Count;
    }

    private static List<ClipResult> SortedResults(List<ClipResult> results)
    {
        lock (results) return results.OrderBy(r => r.StartedAt).ToList();
    }

    private static async Task TestReplayLastFiveSeconds()
    {
        string outDir = Path.Combine(_testRoot, "replay5");
        var engine = new AudioEngine();
        var results = new List<ClipResult>();
        var failures = new List<string>();
        engine.ClipFinalized += r => { lock (results) results.Add(r); };
        engine.ClipFailed += (t, ex) => { lock (failures) failures.Add(t + ": " + ex.Message); };

        var cap = new CaptureOptions { MicEnabled = false, DiscordEnabled = true, PcEnabled = true, ClipLengthFrames = 5 * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = outDir, CreateMultitrackMkv = true, SaveStemWavs = true, FfmpegPath = _ffmpeg };

        await engine.StartSyntheticAsync(cap, outOpt);
        var feeder = new SyntheticFeeder(engine, mic: false, discord: true, pc: true);
        try
        {
            await Task.Delay(2200);
            Check(engine.IsRunning, "Daueraufnahme läuft");
            Check(CountResults(results) == 0, "Noch kein automatischer Clip (nur Rollpuffer)");

            var st = engine.GetLiveStatus();
            Check(st.IsRunning && st.CurrentClipLengthFrames == 5 * 48000, "Puffergröße = 5,0s");
            Check(st.RecordedFrames > 1.6 * 48000 && st.RecordedFrames < 3.2 * 48000, $"Gesamtzeit {st.RecordedFrames / Sr:F2}s");
            Check(st.CurrentClipElapsedFrames > 1.5 * 48000 && st.CurrentClipElapsedFrames < 3.0 * 48000, $"Puffer gefüllt: {st.CurrentClipElapsedFrames / Sr:F2}s");

            await Task.Delay(5000); // insgesamt ca. 7,2 s
            Check(engine.SaveReplayClipNow(), "F9 #1: Speichern ausgelöst");
            Check(await WaitUntil(() => CountResults(results) >= 1, 12000), "Clip 1 wird fertig (max. 12s gewartet)");

            await Task.Delay(5000); // insgesamt ca. 13–15 s
            Check(engine.SaveReplayClipNow(), "F9 #2: Speichern ausgelöst");
            Check(await WaitUntil(() => CountResults(results) >= 2, 12000), "Clip 2 wird fertig");
            await Task.Delay(1500);

            var stats = engine.GetDebugBufferStats();
            Check(stats.ChunkCount <= 2, $"Rollpuffer bleibt klein: {stats.ChunkCount} Chunks im Speicher");
            Check(stats.PinnedChunks == 0, "Keine Chunks mehr gepinnt");
            Check(stats.WorkBytes < 40L * 1024 * 1024, $"Rollpuffer-Größe begrenzt: {stats.WorkBytes / 1024.0 / 1024.0:F1} MB");
        }
        finally
        {
            await feeder.DisposeAsync();
        }

        await engine.StopAsync();
        Check(!engine.IsRunning, "Daueraufnahme beendet");
        Check(failures.Count == 0, "Keine Finalisierungsfehler" + (failures.Count > 0 ? ": " + string.Join("; ", failures) : ""));
        await engine.DisposeAsync();

        var sorted = SortedResults(results);
        Check(sorted.Count == 2, $"Genau 2 Clips (kein Auto-Clip, kein Rest-Clip): {sorted.Count}");
        for (int i = 0; i < sorted.Count && i < 2; i++)
        {
            var r = sorted[i];
            Check(r.DurationSeconds > 4.95 && r.DurationSeconds < 5.05, $"Clip {i + 1}: exakt letzte 5s (Dauer {r.DurationSeconds:F3}s)");
            Check(r.MixWavPath != null && File.Exists(r.MixWavPath), $"Clip {i + 1}: Mix-WAV vorhanden");
            Check(r.MultiTrackMkvPath != null && File.Exists(r.MultiTrackMkvPath), $"Clip {i + 1}: Mehrspur-MKV vorhanden");
            Check(r.StemWavPaths.Length == 3, $"Clip {i + 1}: 3 WAV-Spuren vorhanden");
            if (r.Warning != null) Check(false, $"Clip {i + 1}: unerwartete Warnung: {r.Warning}");

            if (r.MixWavPath != null)
            {
                var mix = ReadWav(r.MixWavPath);
                Check(Math.Abs(mix.DurationSeconds - r.DurationSeconds) < 0.002, $"Clip {i + 1}: Mix-WAV Länge {mix.DurationSeconds:F3}s passt");
                var am = AnalyzeTone(mix, 0, 4.5);
                Check(am.Mag440 > 0.05 && am.Mag880 > 0.05, $"Clip {i + 1}: Mix enthält 440 & 880 Hz");
            }
            if (r.StemWavPaths.Length == 3)
            {
                var mic = AnalyzeTone(ReadWav(r.StemWavPaths[0]), 0, 4.5);
                var disc = AnalyzeTone(ReadWav(r.StemWavPaths[1]), 0, 4.5);
                var pc = AnalyzeTone(ReadWav(r.StemWavPaths[2]), 0, 4.5);
                Check(mic.Rms < 0.0005, $"Clip {i + 1}: Mikrofon-Spur stumm");
                Check(disc.Mag440 > 0.05 && disc.Mag440 > disc.Mag880 * 10.0, $"Clip {i + 1}: Discord-Spur = 440 Hz");
                Check(pc.Mag880 > 0.05 && pc.Mag880 > pc.Mag440 * 10.0, $"Clip {i + 1}: PC-Spur = 880 Hz");
            }
            if (r.MultiTrackMkvPath != null)
            {
                var mkv = ProbeMkv(r.MultiTrackMkvPath);
                Check(mkv.AudioStreams.Count == 4, $"Clip {i + 1}: MKV hat 4 Audiospuren");
                Check(mkv.AudioStreams.Select(s => s.Title).SequenceEqual(new[] { "Mix", "Mikrofon", "Discord", "PC-Audio" }), $"Clip {i + 1}: MKV-Titel korrekt");
                Check(Math.Abs(mkv.DurationSeconds - r.DurationSeconds) < 0.08, $"Clip {i + 1}: MKV-Dauer {mkv.DurationSeconds:F3}s passt");
            }
        }
        if (sorted.Count == 2)
        {
            Check(sorted[1].StartedAt > sorted[0].StartedAt.AddSeconds(4.5), "Zweiter Clip beginnt später als der erste");
        }
    }

    private static async Task TestReplayShortRecording()
    {
        string outDir = Path.Combine(_testRoot, "short");
        var engine = new AudioEngine();
        var results = new List<ClipResult>();
        var failures = new List<string>();
        engine.ClipFinalized += r => { lock (results) results.Add(r); };
        engine.ClipFailed += (t, ex) => { lock (failures) failures.Add(t + ": " + ex.Message); };

        var cap = new CaptureOptions { MicEnabled = false, DiscordEnabled = true, PcEnabled = true, ClipLengthFrames = 10 * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = outDir, CreateMultitrackMkv = true, SaveStemWavs = false, FfmpegPath = _ffmpeg };

        await engine.StartSyntheticAsync(cap, outOpt);
        var feeder = new SyntheticFeeder(engine, mic: false, discord: true, pc: true);
        try
        {
            await Task.Delay(3200);
            Check(engine.SaveReplayClipNow(), "F9 bei erst ~3,2s Aufnahme");
            Check(await WaitUntil(() => CountResults(results) >= 1, 12000), "Clip 1 wird fertig");
            await Task.Delay(3000);
            Check(engine.SaveReplayClipNow(), "F9 erneut nach ~8s Aufnahme");
            Check(await WaitUntil(() => CountResults(results) >= 2, 12000), "Clip 2 wird fertig");
        }
        finally
        {
            await feeder.DisposeAsync();
        }

        await engine.StopAsync();
        await engine.DisposeAsync();
        Check(failures.Count == 0, "Keine Finalisierungsfehler");
        var sorted = SortedResults(results);
        Check(sorted.Count == 2, $"2 Clips erwartet, erhalten {sorted.Count}");
        if (sorted.Count == 2)
        {
            Check(sorted[0].DurationSeconds > 2.8 && sorted[0].DurationSeconds < 4.4, $"Clip 1 enthält die verfügbaren ~3,4s (Dauer {sorted[0].DurationSeconds:F2}s)");
            Check(sorted[1].DurationSeconds > 5.0 && sorted[1].DurationSeconds < 10.05, $"Clip 2 enthält die letzten ~7,9s (Dauer {sorted[1].DurationSeconds:F2}s)");
            foreach (var r in sorted)
            {
                Check(r.MultiTrackMkvPath != null && File.Exists(r.MultiTrackMkvPath), $"{r.Title}: Mehrspur-MKV vorhanden");
                Check(r.StemWavPaths.Length == 0 && !Directory.Exists(Path.Combine(r.FolderPath, "spuren")), $"{r.Title}: keine separaten WAV-Spuren (Option aus)");
                var mix = ReadWav(r.MixWavPath!);
                var a = AnalyzeTone(mix, 0, mix.DurationSeconds);
                Check(a.Mag440 > 0.05 && a.Mag880 > 0.05, $"{r.Title}: Mix enthält beide Töne");
                if (r.MultiTrackMkvPath != null)
                {
                    var mkv = ProbeMkv(r.MultiTrackMkvPath);
                    Check(mkv.AudioStreams.Count == 4, $"{r.Title}: MKV hat 4 Audiospuren");
                }
            }
        }
    }

    private static async Task TestReplayLateDiscord()
    {
        string outDir = Path.Combine(_testRoot, "late");
        var engine = new AudioEngine();
        var results = new List<ClipResult>();
        var failures = new List<string>();
        engine.ClipFinalized += r => { lock (results) results.Add(r); };
        engine.ClipFailed += (t, ex) => { lock (failures) failures.Add(t + ": " + ex.Message); };

        var cap = new CaptureOptions { MicEnabled = false, DiscordEnabled = true, PcEnabled = true, ClipLengthFrames = 12 * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = outDir, CreateMultitrackMkv = true, SaveStemWavs = true, FfmpegPath = _ffmpeg };

        await engine.StartSyntheticAsync(cap, outOpt);
        var feeder = new SyntheticFeeder(engine, mic: false, discord: true, pc: true, discordFromSeconds: 2.6);
        try
        {
            await Task.Delay(7000);
            await feeder.DisposeAsync();
            Check(engine.SaveReplayClipNow(), "F9 nach ~7s (Puffer noch nicht voll)");
            Check(await WaitUntil(() => CountResults(results) >= 1, 12000), "Clip wird fertig");
        }
        finally
        {
            await feeder.DisposeAsync();
        }

        await engine.StopAsync();
        await engine.DisposeAsync();
        Check(failures.Count == 0, "Keine Finalisierungsfehler");
        var sorted = SortedResults(results);
        Check(sorted.Count == 1, $"1 Clip erwartet, erhalten {sorted.Count}");
        if (sorted.Count == 1)
        {
            var r = sorted[0];
            Check(r.DurationSeconds > 6.5 && r.DurationSeconds < 8.0, $"Clip-Dauer {r.DurationSeconds:F2}s");
            Check(r.StemWavPaths.Length == 3, "3 WAV-Spuren vorhanden");
            if (r.StemWavPaths.Length == 3)
            {
                var disc = ReadWav(r.StemWavPaths[1]);
                var pc = ReadWav(r.StemWavPaths[2]);
                var mix = ReadWav(r.MixWavPath!);
                double endStart = Math.Max(0, r.DurationSeconds - 2.2);

                var pcAll = AnalyzeTone(pc, 0.2, r.DurationSeconds - 0.4);
                Check(pcAll.Mag880 > 0.05 && pcAll.Mag880 > pcAll.Mag440 * 10.0, $"PC-Spur durchgehend 880 Hz, kein Discord");

                var discBefore = AnalyzeTone(disc, 0.5, 1.8);
                Check(discBefore.Rms < 0.001, $"Discord-Spur vor Start stumm (RMS {discBefore.Rms:F6})");

                var discEnd = AnalyzeTone(disc, endStart, 2.0);
                Check(discEnd.Mag440 > 0.05 && discEnd.Mag440 > discEnd.Mag880 * 10.0, $"Discord-Spur Ende = 440 Hz");

                var mixBefore = AnalyzeTone(mix, 0.5, 1.8);
                Check(mixBefore.Mag880 > 0.05 && mixBefore.Mag440 < 0.02, $"Mix Anfang nur 880 Hz");

                var mixEnd = AnalyzeTone(mix, endStart, 2.0);
                Check(mixEnd.Mag440 > 0.05 && mixEnd.Mag880 > 0.05, $"Mix Ende enthält beide Töne");
            }
        }
    }

    private static async Task TestRealCapturePassive()
    {
        // Reiner Zuhörtest: Es wird nichts abgespielt. Die vorhandene Audioausgabe
        // (z. B. Spiel/Discord) und das Mikrofon werden passiv in den Rollpuffer aufgenommen.
        var expectedDiscord = ProcessDetector.FindDiscord();
        Console.WriteLine($"  Discord erkannt: {(expectedDiscord != null ? expectedDiscord.DisplayName + " PID " + expectedDiscord.Pid : "nicht gestartet")}");

        string outDir = Path.Combine(_testRoot, "real");
        var engine = new AudioEngine();
        var results = new List<ClipResult>();
        var failures = new List<string>();
        var notices = new List<string>();
        engine.ClipFinalized += r => { lock (results) results.Add(r); };
        engine.ClipFailed += (t, ex) => { lock (failures) failures.Add(t + ": " + ex.Message); };
        engine.Notice += n => { lock (notices) notices.Add(n.Level + ": " + n.Message); };

        var cap = new CaptureOptions { MicEnabled = true, DiscordEnabled = true, PcEnabled = true, ClipLengthFrames = 10 * 48000 };
        var outOpt = new OutputOptions { OutputDirectory = outDir, CreateMultitrackMkv = true, SaveStemWavs = false, FfmpegPath = _ffmpeg };

        await engine.StartAsync(cap, outOpt);
        Check(engine.IsRunning, "Echte Daueraufnahme läuft (Mikrofon, Discord, PC-Audio)");
        Check(engine.DiscordPid == expectedDiscord?.Pid, "Engine verwendet die aktuell erkannte Discord-PID");
        await Task.Delay(2600);
        Check(CountResults(results) == 0, "Noch kein automatischer Clip");
        var st = engine.GetLiveStatus();
        Check(st.IsRunning && st.RecordedFrames > 1.5 * 48000, $"Live-Status Gesamtzeit {st.RecordedFrames / Sr:F2}s");
        Check(engine.SaveReplayClipNow(), "F9: letzte Minuten verfügbarer Aufnahme anfordern");
        Check(await WaitUntil(() => CountResults(results) >= 1, 15000), "Clip wird fertig");
        await Task.Delay(300);
        Check(CountResults(results) == 1, "Weiterhin nur 1 Clip (kein Auto-Clip)");
        await engine.StopAsync();
        await engine.DisposeAsync();

        Check(failures.Count == 0, "Keine Finalisierungsfehler" + (failures.Count > 0 ? ": " + string.Join("; ", failures) : ""));
        if (notices.Count > 0) Console.WriteLine("  Hinweise: " + string.Join(" | ", notices));
        Check(notices.Count == 0, "Keine Warnungen/Hinweise" + (notices.Count > 0 ? ": " + string.Join(" | ", notices) : ""));
        var sorted = SortedResults(results);
        Check(sorted.Count == 1, $"1 Clip erwartet, erhalten {sorted.Count}");
        if (sorted.Count == 1)
        {
            var r = sorted[0];
            Check(r.DurationSeconds > 2.0 && r.DurationSeconds < 4.2, $"Clip-Dauer {r.DurationSeconds:F2}s");
            Check(r.MixWavPath != null && File.Exists(r.MixWavPath), "Mix-WAV vorhanden");
            Check(r.MultiTrackMkvPath != null && File.Exists(r.MultiTrackMkvPath), "Mehrspur-MKV vorhanden");
            if (r.MultiTrackMkvPath != null)
            {
                var mkv = ProbeMkv(r.MultiTrackMkvPath);
                Check(mkv.AudioStreams.Count == 4, $"MKV hat 4 Audiospuren ({mkv.AudioStreams.Count})");
                Check(mkv.AudioStreams.Select(s => s.Title).SequenceEqual(new[] { "Mix", "Mikrofon", "Discord", "PC-Audio" }), "MKV-Titel korrekt");
                Check(Math.Abs(mkv.DurationSeconds - r.DurationSeconds) < 0.08, $"MKV-Dauer {mkv.DurationSeconds:F2}s passt");
            }
            var mix = ReadWav(r.MixWavPath!);
            Check(Math.Abs(mix.DurationSeconds - r.DurationSeconds) < 0.002, $"Mix-WAV Länge {mix.DurationSeconds:F2}s passt");
        }
    }

    /// <summary>Erzeugt Sinussignale und speist sie direkt in die Engine ein – ohne Audioausgabe.</summary>
    private sealed class SyntheticFeeder : IAsyncDisposable
    {
        private readonly AudioEngine _engine;
        private readonly bool _mic;
        private readonly bool _discord;
        private readonly bool _pc;
        private readonly long _discordFromFrame;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;
        private bool _disposed;

        public SyntheticFeeder(AudioEngine engine, bool mic, bool discord, bool pc, double discordFromSeconds = 0)
        {
            _engine = engine;
            _mic = mic;
            _discord = discord;
            _pc = pc;
            _discordFromFrame = (long)(discordFromSeconds * Sr);
            _task = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            var sw = Stopwatch.StartNew();
            long generated = 0;
            while (!_cts.IsCancellationRequested)
            {
                long target = (long)(sw.Elapsed.TotalSeconds * Sr);
                while (generated < target && !_cts.IsCancellationRequested)
                {
                    int n = (int)Math.Min(480, target - generated);
                    if (n > 0)
                    {
                        if (_discord) FeedRange(TrackKind.Discord, generated, n, _discordFromFrame, 440.0, 0.16);
                        if (_pc) FeedRange(TrackKind.Pc, generated, n, 0, 880.0, 0.16);
                        if (_mic) FeedRange(TrackKind.Mic, generated, n, 0, 0.0, 0.0);
                        generated += n;
                    }
                }
                try { await Task.Delay(5, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void FeedRange(TrackKind track, long chunkStart, int chunkFrames, long fromFrame, double freq, double amplitude)
        {
            long start = Math.Max(chunkStart, fromFrame);
            long end = chunkStart + chunkFrames;
            if (end <= start) return;
            int n = (int)(end - start);
            var buffer = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                double v = amplitude * Math.Sin(2.0 * Math.PI * freq * (start + i) / Sr);
                buffer[i * 2] = (float)v;
                buffer[i * 2 + 1] = (float)v;
            }
            _engine.InjectSyntheticAtFrame(track, start, buffer);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            _cts.Cancel();
            try { await _task.ConfigureAwait(false); } catch { /* egal */ }
            _cts.Dispose();
        }
    }

    private sealed class WavData
    {
        public double[] Mono { get; init; } = [];
        public double DurationSeconds { get; init; }
        public double Rms { get; init; }
    }

    private static WavData ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
            throw new InvalidDataException("Kein gültiges WAV: " + path);

        int pos = 12;
        int channels = 2, bits = 16, sampleRate = 48000;
        int dataOffset = -1, dataLength = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(bytes, pos + 10);
                sampleRate = BitConverter.ToInt32(bytes, pos + 12);
                bits = BitConverter.ToInt16(bytes, pos + 22);
            }
            else if (id == "data")
            {
                dataOffset = pos + 8;
                dataLength = Math.Min(size, bytes.Length - dataOffset);
                break;
            }
            pos += 8 + size + (size & 1);
        }
        if (dataOffset < 0 || bits != 16) throw new InvalidDataException("Unerwartetes WAV-Format: " + path);

        int frameBytes = channels * 2;
        int frames = dataLength / frameBytes;
        var mono = new double[frames];
        double sumSq = 0;
        for (int i = 0; i < frames; i++)
        {
            int o = dataOffset + i * frameBytes;
            double l = BitConverter.ToInt16(bytes, o) / 32768.0;
            double r = BitConverter.ToInt16(bytes, o + 2) / 32768.0;
            double v = (l + r) * 0.5;
            mono[i] = v;
            sumSq += v * v;
        }
        return new WavData
        {
            Mono = mono,
            DurationSeconds = frames / (double)sampleRate,
            Rms = frames > 0 ? Math.Sqrt(sumSq / frames) : 0
        };
    }

    private readonly record struct ToneStats(double Rms, double Mag440, double Mag880);

    private static ToneStats AnalyzeTone(WavData wav, double startSeconds, double lengthSeconds)
    {
        int start = Math.Clamp((int)(startSeconds * Sr), 0, wav.Mono.Length);
        int end = Math.Clamp(start + (int)(lengthSeconds * Sr), start, wav.Mono.Length);
        int n = end - start;
        if (n <= 0) return new ToneStats(0, 0, 0);

        double sumSq = 0, re440 = 0, im440 = 0, re880 = 0, im880 = 0;
        double w440 = 2 * Math.PI * 440 / Sr, w880 = 2 * Math.PI * 880 / Sr;
        for (int i = 0; i < n; i++)
        {
            double x = wav.Mono[start + i];
            sumSq += x * x;
            re440 += x * Math.Cos(w440 * i);
            im440 -= x * Math.Sin(w440 * i);
            re880 += x * Math.Cos(w880 * i);
            im880 -= x * Math.Sin(w880 * i);
        }
        return new ToneStats(
            Math.Sqrt(sumSq / n),
            2 * Math.Sqrt(re440 * re440 + im440 * im440) / n,
            2 * Math.Sqrt(re880 * re880 + im880 * im880) / n);
    }

    private sealed record MkvStream(int Index, string Codec, int Channels, string SampleRate, string Title);
    private sealed record MkvInfo(List<MkvStream> AudioStreams, double DurationSeconds);

    private static MkvInfo ProbeMkv(string path)
    {
        var psi = new ProcessStartInfo(_ffprobe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in new[] { "-v", "error", "-show_entries", "format=duration:stream=index,codec_type,codec_name,channels,sample_rate:stream_tags=title", "-of", "json", path })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("ffprobe konnte nicht gestartet werden.");
        string json = p.StandardOutput.ReadToEnd();
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        if (p.ExitCode != 0) throw new InvalidOperationException("ffprobe-Fehler: " + err);

        using var doc = JsonDocument.Parse(json);
        var streams = new List<MkvStream>();
        if (doc.RootElement.TryGetProperty("streams", out var arr))
        {
            foreach (var s in arr.EnumerateArray())
            {
                string type = s.TryGetProperty("codec_type", out var ct) ? ct.GetString() ?? "" : "";
                if (type != "audio") continue;
                int idx = s.TryGetProperty("index", out var ix) ? ix.GetInt32() : 0;
                string codec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                int ch = s.TryGetProperty("channels", out var chp) ? chp.GetInt32() : 0;
                string sr = s.TryGetProperty("sample_rate", out var srp) ? srp.GetString() ?? "" : "";
                string title = "";
                if (s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("title", out var tp)) title = tp.GetString() ?? "";
                streams.Add(new MkvStream(idx, codec, ch, sr, title));
            }
        }
        double duration = 0;
        if (doc.RootElement.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var dur))
            duration = double.Parse(dur.GetString() ?? "0", CultureInfo.InvariantCulture);
        return new MkvInfo(streams, duration);
    }
}
