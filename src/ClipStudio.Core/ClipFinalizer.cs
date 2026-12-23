using System.Diagnostics;
using System.Globalization;

namespace ClipStudio.Core;

/// <summary>
/// Erzeugt aus den Rohspuren eines Clips die fertigen Dateien:
/// Mix-WAV (48 kHz, 16 Bit, Stereo), optional Mehrspur-MKV (FLAC) und optionale Einzelspuren (WAV).
/// </summary>
internal static class ClipFinalizer
{
    private const int BlockFrames = 32768;
    private const float PeakLimit = 0.985f;

    public static async Task<ClipResult> FinalizeAsync(ClipSaveJob job, OutputOptions options, float[] gains, string? ffmpegPath)
    {
        long clipFrames = job.TotalFrames;
        if (clipFrames <= 0) throw new InvalidOperationException("Clip ist leer.");

        string outputRoot = options.OutputDirectory;
        Directory.CreateDirectory(outputRoot);

        string baseName = "Clip_" + job.ClipStartLocal.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        string folder = GetUniqueFolderPath(outputRoot, baseName);
        string folderName = Path.GetFileName(folder);
        Directory.CreateDirectory(folder);

        bool wantMkvOption = options.CreateMultitrackMkv;
        string? ffmpeg = null;
        if (wantMkvOption)
        {
            ffmpeg = !string.IsNullOrWhiteSpace(ffmpegPath) && File.Exists(ffmpegPath)
                ? ffmpegPath
                : FfmpegLocator.Find();
        }
        bool wantMkv = wantMkvOption && !string.IsNullOrWhiteSpace(ffmpeg) && File.Exists(ffmpeg);
        bool saveStems = options.SaveStemWavs;
        bool deliverStems = saveStems || !wantMkv;

        string finalStemDir = Path.Combine(folder, "spuren");
        string tmpStemDir = Path.Combine(job.TempDir, "mkv_stems");
        string stemDir = deliverStems ? finalStemDir : tmpStemDir;
        string[] stemPaths = new string[3];
        for (int i = 0; i < 3; i++)
        {
            stemPaths[i] = Path.Combine(stemDir, AudioConst.StemFileNames[i]);
        }

        string mixPath = Path.Combine(folder, folderName + "_mix.wav");
        string mkvPath = Path.Combine(folder, folderName + "_mehrspur.mkv");

        try
        {
            float peak = ComputeMixPeak(job, gains);
            float scale = peak > PeakLimit ? PeakLimit / peak : 1f;

            WriteWavFiles(job, gains, scale, mixPath, stemPaths);

            string? warning = null;
            bool mkvOk = false;

            if (wantMkvOption && !wantMkv)
            {
                warning = "FFmpeg nicht gefunden – Mehrspur-MKV übersprungen. Die Spuren wurden als WAV gespeichert.";
            }

            if (wantMkv)
            {
                string tmpMkv = Path.Combine(folder, folderName + ".tmp.mkv");
                try
                {
                    await RunFfmpegAsync(ffmpeg!, mixPath, stemPaths, tmpMkv, folderName).ConfigureAwait(false);
                    File.Move(tmpMkv, mkvPath);
                    mkvOk = true;
                    if (!saveStems) TryDeleteDirectory(tmpStemDir);
                }
                catch (Exception ex)
                {
                    Log.Error("FFmpeg-Muxing fehlgeschlagen", ex);
                    TryDeleteFile(tmpMkv);
                    warning = "Mehrspur-MKV fehlgeschlagen (" + FirstLine(ex.Message) + "). Die Spuren liegen als WAV-Dateien vor.";
                    if (!saveStems)
                    {
                        try
                        {
                            Directory.CreateDirectory(finalStemDir);
                            foreach (var stem in stemPaths)
                            {
                                string dest = Path.Combine(finalStemDir, Path.GetFileName(stem));
                                if (File.Exists(stem)) File.Move(stem, dest, overwrite: true);
                            }
                            deliverStems = true;
                        }
                        catch (Exception moveEx)
                        {
                            Log.Error("Spuren konnten nach MKV-Fehler nicht verschoben werden", moveEx);
                        }
                        TryDeleteDirectory(tmpStemDir);
                    }
                }
            }

            List<string> deliveredStems = [];
            if (deliverStems && Directory.Exists(finalStemDir))
            {
                foreach (var name in AudioConst.StemFileNames)
                {
                    string p = Path.Combine(finalStemDir, name);
                    if (File.Exists(p)) deliveredStems.Add(p);
                }
            }

            long size = GetFolderSize(folder);

            return new ClipResult
            {
                FolderPath = folder,
                Title = folderName,
                StartedAt = job.ClipStartOffset,
                DurationSeconds = clipFrames / (double)AudioConst.SampleRate,
                MixWavPath = File.Exists(mixPath) ? mixPath : null,
                MultiTrackMkvPath = mkvOk ? mkvPath : null,
                StemWavPaths = deliveredStems.ToArray(),
                SizeBytes = size,
                MultiTrackAvailable = mkvOk,
                Warning = warning,
                MixScale = scale
            };
        }
        catch
        {
            TryDeleteDirectory(folder);
            throw;
        }
    }

    private static float ComputeMixPeak(ClipSaveJob job, float[] gains)
    {
        float g0 = Gain(gains, 0), g1 = Gain(gains, 1), g2 = Gain(gains, 2);
        long clipFrames = job.TotalFrames;
        ChunkedRawReader[] readers =
        [
            new(job, 0),
            new(job, 1),
            new(job, 2)
        ];
        try
        {
            float[][] buffers = [new float[BlockFrames * 2], new float[BlockFrames * 2], new float[BlockFrames * 2]];
            float[] b0 = buffers[0], b1 = buffers[1], b2 = buffers[2];
            float peak = 0f;

            for (long pos = 0; pos < clipFrames; pos += BlockFrames)
            {
                int n = (int)Math.Min(BlockFrames, clipFrames - pos);
                int samples = n * AudioConst.Channels;
                readers[0].ReadFrames(b0, n);
                readers[1].ReadFrames(b1, n);
                readers[2].ReadFrames(b2, n);

                for (int i = 0; i < samples; i++)
                {
                    float m = b0[i] * g0 + b1[i] * g1 + b2[i] * g2;
                    float a = Math.Abs(m);
                    if (a > peak) peak = a;
                }
            }
            return peak;
        }
        finally
        {
            foreach (var r in readers) r.Dispose();
        }
    }

    private static void WriteWavFiles(ClipSaveJob job, float[] gains, float mixScale, string mixPath, string[] stemPaths)
    {
        float g0 = Math.Clamp(Gain(gains, 0) * mixScale, 0f, 4f);
        float g1 = Math.Clamp(Gain(gains, 1) * mixScale, 0f, 4f);
        float g2 = Math.Clamp(Gain(gains, 2) * mixScale, 0f, 4f);
        long clipFrames = job.TotalFrames;

        ChunkedRawReader[] readers =
        [
            new(job, 0),
            new(job, 1),
            new(job, 2)
        ];
        Pcm16WavWriter?[] stemWriters = new Pcm16WavWriter?[3];
        Pcm16WavWriter? mixWriter = null;

        try
        {
            for (int t = 0; t < 3; t++)
            {
                stemWriters[t] = new Pcm16WavWriter(stemPaths[t]);
            }
            mixWriter = new Pcm16WavWriter(mixPath);

            float[][] buffers = [new float[BlockFrames * 2], new float[BlockFrames * 2], new float[BlockFrames * 2]];
            float[] b0 = buffers[0], b1 = buffers[1], b2 = buffers[2];
            float[] mix = new float[BlockFrames * 2];

            for (long pos = 0; pos < clipFrames; pos += BlockFrames)
            {
                int n = (int)Math.Min(BlockFrames, clipFrames - pos);
                int samples = n * AudioConst.Channels;
                readers[0].ReadFrames(b0, n);
                readers[1].ReadFrames(b1, n);
                readers[2].ReadFrames(b2, n);

                stemWriters[0]!.WriteFloats(b0.AsSpan(0, samples));
                stemWriters[1]!.WriteFloats(b1.AsSpan(0, samples));
                stemWriters[2]!.WriteFloats(b2.AsSpan(0, samples));

                for (int i = 0; i < samples; i++)
                {
                    mix[i] = b0[i] * g0 + b1[i] * g1 + b2[i] * g2;
                }
                mixWriter.WriteFloats(mix.AsSpan(0, samples));
            }

            for (int t = 0; t < 3; t++)
            {
                stemWriters[t]!.Dispose();
                stemWriters[t] = null;
            }
            mixWriter.Dispose();
            mixWriter = null;
        }
        finally
        {
            foreach (var r in readers)
            {
                try { r.Dispose(); } catch { /* egal */ }
            }
            for (int t = 0; t < 3; t++)
            {
                try { stemWriters[t]?.Dispose(); } catch { /* egal */ }
            }
            try { mixWriter?.Dispose(); } catch { /* egal */ }
        }
    }

    private static float Gain(float[] gains, int index)
    {
        if (gains == null || index >= gains.Length) return 1f;
        float g = gains[index];
        if (float.IsNaN(g) || g < 0f) return 0f;
        return Math.Min(g, 4f);
    }

    private static async Task RunFfmpegAsync(string ffmpegPath, string mixPath, string[] stemPaths, string outputPath, string title)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(outputPath) ?? Path.GetTempPath()
        };

        void Add(params string[] args)
        {
            foreach (var a in args) psi.ArgumentList.Add(a);
        }

        Add("-y", "-hide_banner", "-loglevel", "error", "-nostdin");
        Add("-i", mixPath);
        foreach (var stem in stemPaths) Add("-i", stem);
        Add("-map", "0:a:0", "-map", "1:a:0", "-map", "2:a:0", "-map", "3:a:0", "-map_metadata", "-1");
        Add("-c:a", "flac", "-compression_level", "5");
        for (int i = 0; i < AudioConst.MkvTrackTitles.Length; i++)
        {
            Add($"-metadata:s:a:{i}", $"title={AudioConst.MkvTrackTitles[i]}");
            Add($"-metadata:s:a:{i}", $"handler_name={AudioConst.MkvTrackTitles[i]}");
        }
        Add("-metadata", $"title={title}");
        Add(outputPath);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg konnte nicht gestartet werden.");
        var errTask = proc.StandardError.ReadToEndAsync();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* egal */ }
            throw new TimeoutException("FFmpeg hat zu lange gebraucht.");
        }

        string err = (await errTask.ConfigureAwait(false)).Trim();
        _ = await outTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            if (err.Length > 600) err = err[^600..];
            throw new InvalidOperationException($"FFmpeg Exitcode {proc.ExitCode}: {err}");
        }
        var info = new FileInfo(outputPath);
        if (!info.Exists || info.Length == 0)
        {
            throw new InvalidOperationException("FFmpeg hat keine Ausgabedatei erzeugt.");
        }
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "unbekannter Fehler";
        int idx = text.IndexOfAny(['\r', '\n']);
        string line = idx >= 0 ? text[..idx] : text;
        return line.Length > 180 ? line[..180] + "…" : line;
    }

    private static string GetUniqueFolderPath(string root, string baseName)
    {
        string candidate = Path.Combine(root, baseName);
        if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        for (int i = 2; i < 10000; i++)
        {
            candidate = Path.Combine(root, $"{baseName}_{i}");
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
        return Path.Combine(root, baseName + "_" + Guid.NewGuid().ToString("N")[..6]);
    }

    private static long GetFolderSize(string folder)
    {
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { /* egal */ }
            }
        }
        catch
        {
            // egal
        }
        return total;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Ordner konnte nicht gelöscht werden: " + path, ex);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Warn("Datei konnte nicht gelöscht werden: " + path, ex);
        }
    }
}
