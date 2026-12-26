using System.Diagnostics;
using System.Globalization;

namespace ClipStudio.Core;

/// <summary>
/// Erzeugt aus Audio-Chunks + optionalen Video-Snapshots genau eine Master-MKV:
/// n Videospuren (Stream-Copy) + 4 Audiospuren (Mix, Mikrofon, Discord, PC-Audio) + Metadaten-Tags.
/// Es werden keine WAV-Dateien oder Sidecar-JSONs in der Bibliothek abgelegt.
/// </summary>
internal static class ClipFinalizer
{
    private const int BlockFrames = 32768;
    private const float PeakLimit = 0.985f;

    public static async Task<ClipResult> FinalizeAsync(ClipSaveJob job, string clipsDirectory, float[] gains, OutputOptions options, string ffmpegPath, bool separateSpotify = false)
    {
        long clipFrames = job.TotalFrames;
        if (clipFrames <= 0) throw new InvalidOperationException("Clip is empty.");
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new InvalidOperationException("FFmpeg was not found (required to write the master MKV).");

        Directory.CreateDirectory(clipsDirectory);
        string tempDir = job.TempDir;
        Directory.CreateDirectory(tempDir);
        string? tempOutput = null;
        string? finalPath = null;

        try
        {
            // 1. Audio: Mix + 4 Rohspuren (Mic, Discord, Spotify, PC) als temporäre WAVs im Arbeitsordner.
            float peak = ComputeMixPeak(job, gains, separateSpotify);
            float scale = peak > PeakLimit ? PeakLimit / peak : 1f;
            string mixWav = Path.Combine(tempDir, "mix.wav");
            string[] stemWavs =
            [
                Path.Combine(tempDir, "mic.wav"),
                Path.Combine(tempDir, "discord.wav"),
                Path.Combine(tempDir, "spotify.wav"),
                Path.Combine(tempDir, "pc.wav")
            ];
            WriteAudioWavs(job, gains, scale, mixWav, stemWavs, separateSpotify);

            // 2. Video: TS-Dateien aus den Snapshots schreiben (Daueraufnahme nutzt vorhandene Temp-TS).
            var videoSnapshots = job.VideoSnapshots.Where(v => v.EndFrame > v.StartFrame).ToList();
            var videoPaths = new List<string>();
            var videoSnapshotsUsed = new List<VideoClipSnapshot>();
            for (int i = 0; i < videoSnapshots.Count; i++)
            {
                var snap = videoSnapshots[i];
                string? tsPath = null;
                if (!string.IsNullOrWhiteSpace(snap.TempTsFilePath) && File.Exists(snap.TempTsFilePath) && new FileInfo(snap.TempTsFilePath).Length > 0)
                {
                    tsPath = snap.TempTsFilePath;
                }
                else if (snap.GopData.Count > 0)
                {
                    tsPath = Path.Combine(tempDir, $"video_{i}.ts");
                    using var fs = new FileStream(tsPath, FileMode.Create, FileAccess.Write, FileShare.Read, 256 * 1024);
                    if (snap.PatPmt.Length > 0) fs.Write(snap.PatPmt);
                    foreach (var g in snap.GopData) fs.Write(g);
                }
                if (tsPath != null && new FileInfo(tsPath).Length > 0)
                {
                    videoPaths.Add(tsPath);
                    videoSnapshotsUsed.Add(snap);
                }
            }

            bool hadVideoRequested = videoSnapshots.Count > 0;
            string? warning = null;
            if (hadVideoRequested && videoPaths.Count == 0)
            {
                warning = "Video tracks were empty – clip was saved with audio only.";
            }

            // 3. Dateiname + Zielpfad.
            DateTimeOffset recordedLocal = job.ClipStartOffset;
            string fileName = ClipNaming.BuildFileName(recordedLocal, job.Title, job.ClipId);
            finalPath = ClipNaming.GetUniqueFilePath(clipsDirectory, fileName);
            tempOutput = Path.Combine(clipsDirectory, "." + Path.GetFileName(finalPath) + ".tmp.mkv");

            // 4. FFmpeg-Argumente bauen.
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin" };
            int nV = videoPaths.Count;
            for (int i = 0; i < nV; i++)
            {
                double deltaSec = (videoSnapshotsUsed[i].StartFrame - job.StartFrame) / (double)AudioConst.SampleRate;
                if (deltaSec > 0.0005)
                {
                    args.Add("-itsoffset");
                    args.Add(deltaSec.ToString("0.###", CultureInfo.InvariantCulture));
                }
                args.AddRange(["-i", videoPaths[i]]);
            }
            string[] audioPaths = [mixWav, stemWavs[0], stemWavs[1], stemWavs[2], stemWavs[3]];
            foreach (var p in audioPaths) args.AddRange(["-i", p]);

            const int audioTrackCount = 5;
            for (int i = 0; i < nV; i++) args.AddRange(["-map", $"{i}:v:0"]);
            for (int a = 0; a < audioTrackCount; a++) args.AddRange(["-map", $"{nV + a}:a:0"]);

            if (nV > 0) args.AddRange(["-c:v", "copy"]);

            switch (options.AudioCodec)
            {
                case AudioCodecKind.Aac:
                    args.AddRange(["-c:a", "aac", "-b:a", $"{Math.Clamp(options.AudioBitrateKbps, 64, 512)}k"]);
                    break;
                case AudioCodecKind.Flac:
                    args.AddRange(["-c:a", "flac", "-compression_level", "5"]);
                    break;
                default:
                    args.AddRange(["-c:a", "libopus", "-b:a", $"{Math.Clamp(options.AudioBitrateKbps, 48, 512)}k", "-vbr", "on"]);
                    break;
            }

            args.AddRange(["-map_metadata", "-1", "-map_chapters", "-1", "-max_muxing_queue_size", "4096"]);

            // Stream-Titel
            for (int i = 0; i < nV; i++)
            {
                string label = string.IsNullOrWhiteSpace(videoSnapshotsUsed[i].MonitorLabel) ? $"Video {i + 1}" : videoSnapshotsUsed[i].MonitorLabel;
                args.AddRange([$"-metadata:s:v:{i}", $"title={SanitizeTag(label)}", $"-metadata:s:v:{i}", $"handler_name={SanitizeTag(label)}", $"-metadata:s:v:{i}", "language=deu"]);
            }
            for (int a = 0; a < audioTrackCount; a++)
            {
                string label = AudioConst.AudioTrackTitles[a];
                args.AddRange([$"-metadata:s:a:{a}", $"title={label}", $"-metadata:s:a:{a}", $"handler_name={label}", $"-metadata:s:a:{a}", "language=deu"]);
            }

            // Globale Metadaten (Matroska-Tags)
            string id = string.IsNullOrWhiteSpace(job.ClipId) ? Guid.NewGuid().ToString("N") : job.ClipId;
            string title = string.IsNullOrWhiteSpace(job.Title) ? "Clip" : job.Title.Trim();
            DateTimeOffset recordedUtc = recordedLocal.ToUniversalTime();
            var tags = new Dictionary<string, string>
            {
                ["title"] = title,
                ["date"] = recordedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["comment"] = $"ClipStudio · {job.Mode} · {(nV == 0 ? "Audio" : string.Join(" + ", videoSnapshotsUsed.Select(v => v.MonitorLabel)))}",
                ["CLIPSTUDIO_ID"] = id,
                ["CLIPSTUDIO_SCHEMA"] = "1",
                ["RECORDED_AT"] = recordedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["RECORDED_AT_LOCAL"] = recordedLocal.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                ["TIMEZONE_OFFSET_MIN"] = ((int)recordedLocal.Offset.TotalMinutes).ToString(CultureInfo.InvariantCulture),
                ["CLIPSTUDIO_DURATION"] = (clipFrames / (double)AudioConst.SampleRate).ToString("0.000", CultureInfo.InvariantCulture),
                ["CLIPSTUDIO_MODE"] = job.Mode,
                ["CLIPSTUDIO_SOURCE"] = job.Source,
                ["CLIPSTUDIO_VIDEO_TRACKS"] = nV.ToString(CultureInfo.InvariantCulture),
                ["CLIPSTUDIO_MONITORS"] = string.Join("; ", videoSnapshotsUsed.Select(v => v.MonitorLabel)),
                ["CLIPSTUDIO_VIDEO"] = nV == 0 ? "none" : string.Join("; ", videoSnapshotsUsed.Select(v => $"{v.CodecTag} {v.Width}x{v.Height}@{v.Fps}")),
                ["CLIPSTUDIO_ENCODER"] = nV == 0 ? "none" : string.Join("; ", videoSnapshotsUsed.Select(v => v.EncoderName)),
                ["CLIPSTUDIO_AUDIO"] = options.AudioCodec.ToString().ToLowerInvariant(),
                ["CLIPSTUDIO_AUDIO_TRACKS"] = audioTrackCount.ToString(CultureInfo.InvariantCulture),
                ["CLIPSTUDIO_AUDIO_BITRATE"] = options.AudioCodec == AudioCodecKind.Flac ? "lossless" : options.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture)
            };
            if (videoSnapshotsUsed.Count > 0)
            {
                tags["CLIPSTUDIO_VIDEO_RES"] = string.Join("; ", videoSnapshotsUsed.Select(v => $"{v.Width}x{v.Height}"));
                tags["CLIPSTUDIO_FPS"] = string.Join("; ", videoSnapshotsUsed.Select(v => v.Fps.ToString(CultureInfo.InvariantCulture)));
                tags["CLIPSTUDIO_VIDEO_BITRATE"] = string.Join("; ", videoSnapshotsUsed.Select(v => v.TargetBitrateMbps.ToString("0.0", CultureInfo.InvariantCulture)));
            }
            foreach (var kv in job.ExtraTags)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null) tags[kv.Key] = kv.Value;
            }
            foreach (var kv in tags)
            {
                args.AddRange(["-metadata", $"{kv.Key}={SanitizeTag(kv.Value)}"]);
            }

            args.AddRange(["-f", "matroska", tempOutput]);
            await RunFfmpegAsync(ffmpegPath, args, "Muxing the master MKV").ConfigureAwait(false);
            if (!File.Exists(tempOutput) || new FileInfo(tempOutput).Length == 0) throw new InvalidOperationException("FFmpeg did not create an output file.");
            File.Move(tempOutput, finalPath);
            tempOutput = null;

            long size = new FileInfo(finalPath).Length;
            DateTimeOffset started = recordedLocal;
            string monitors = string.Join(" + ", videoSnapshotsUsed.Select(v => v.MonitorLabel).Where(s => !string.IsNullOrWhiteSpace(s)));
            int videoTracks = videoSnapshotsUsed.Count;

            return new ClipResult
            {
                FolderPath = clipsDirectory,
                MkvPath = finalPath,
                Title = title,
                Id = id,
                StartedAt = started,
                DurationSeconds = clipFrames / (double)AudioConst.SampleRate,
                SizeBytes = size,
                VideoTrackCount = videoTracks,
                AudioTrackCount = audioTrackCount,
                Mode = job.Mode,
                Source = job.Source,
                Monitors = monitors,
                Warning = warning,
                MixScale = scale
            };
        }
        catch
        {
            try { if (tempOutput != null && File.Exists(tempOutput)) File.Delete(tempOutput); } catch { /* egal */ }
            try { if (finalPath != null && File.Exists(finalPath)) File.Delete(finalPath); } catch { /* egal */ }
            throw;
        }
    }

    private static string SanitizeTag(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private static float ComputeMixPeak(ClipSaveJob job, float[] gains, bool separateSpotify)
    {
        float g0 = Gain(gains, 0), g1 = Gain(gains, 1), g2 = Gain(gains, 2), g3 = Gain(gains, 3);
        long clipFrames = job.TotalFrames;
        ChunkedRawReader[] readers = [new(job, 0), new(job, 1), new(job, 2), new(job, 3)];
        try
        {
            float[][] buffers = [new float[BlockFrames * 2], new float[BlockFrames * 2], new float[BlockFrames * 2], new float[BlockFrames * 2]];
            float[] b0 = buffers[0], b1 = buffers[1], b2 = buffers[2], b3 = buffers[3];
            float peak = 0f;
            for (long pos = 0; pos < clipFrames; pos += BlockFrames)
            {
                int n = (int)Math.Min(BlockFrames, clipFrames - pos);
                int samples = n * AudioConst.Channels;
                for (int t = 0; t < 4; t++) readers[t].ReadFrames(buffers[t], n);
                for (int i = 0; i < samples; i++)
                {
                    float pc = separateSpotify ? b3[i] - b2[i] : b3[i];
                    float m = b0[i] * g0 + b1[i] * g1 + b2[i] * g2 + pc * g3;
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

    private static void WriteAudioWavs(ClipSaveJob job, float[] gains, float mixScale, string mixPath, string[] stemPaths, bool separateSpotify)
    {
        float g0 = Math.Clamp(Gain(gains, 0) * mixScale, 0f, 4f);
        float g1 = Math.Clamp(Gain(gains, 1) * mixScale, 0f, 4f);
        float g2 = Math.Clamp(Gain(gains, 2) * mixScale, 0f, 4f);
        float g3 = Math.Clamp(Gain(gains, 3) * mixScale, 0f, 4f);
        long clipFrames = job.TotalFrames;

        ChunkedRawReader[] readers = [new(job, 0), new(job, 1), new(job, 2), new(job, 3)];
        Pcm16WavWriter?[] stemWriters = new Pcm16WavWriter?[4];
        Pcm16WavWriter? mixWriter = null;
        try
        {
            for (int t = 0; t < 4; t++) stemWriters[t] = new Pcm16WavWriter(stemPaths[t]);
            mixWriter = new Pcm16WavWriter(mixPath);

            float[][] buffers = [new float[BlockFrames * 2], new float[BlockFrames * 2], new float[BlockFrames * 2], new float[BlockFrames * 2]];
            float[] b0 = buffers[0], b1 = buffers[1], b2 = buffers[2], b3 = buffers[3];
            float[] pcClean = new float[BlockFrames * 2];
            float[] mix = new float[BlockFrames * 2];

            for (long pos = 0; pos < clipFrames; pos += BlockFrames)
            {
                int n = (int)Math.Min(BlockFrames, clipFrames - pos);
                int samples = n * AudioConst.Channels;
                for (int t = 0; t < 4; t++) readers[t].ReadFrames(buffers[t], n);

                if (separateSpotify)
                {
                    // PC loopback still contains Spotify (process loopback can exclude only one tree, Discord);
                    // subtract the separately captured Spotify stem so PC Audio stays "all other apps".
                    for (int i = 0; i < samples; i++) pcClean[i] = b3[i] - b2[i];
                }
                else
                {
                    Array.Copy(b3, pcClean, samples);
                }

                stemWriters[0]!.WriteFloats(b0.AsSpan(0, samples));
                stemWriters[1]!.WriteFloats(b1.AsSpan(0, samples));
                stemWriters[2]!.WriteFloats(b2.AsSpan(0, samples));
                stemWriters[3]!.WriteFloats(pcClean.AsSpan(0, samples));

                for (int i = 0; i < samples; i++) mix[i] = b0[i] * g0 + b1[i] * g1 + b2[i] * g2 + pcClean[i] * g3;
                mixWriter.WriteFloats(mix.AsSpan(0, samples));
            }

            for (int t = 0; t < 4; t++) { stemWriters[t]!.Dispose(); stemWriters[t] = null; }
            mixWriter.Dispose();
            mixWriter = null;
        }
        finally
        {
            foreach (var r in readers) { try { r.Dispose(); } catch { /* egal */ } }
            for (int t = 0; t < 4; t++) { try { stemWriters[t]?.Dispose(); } catch { /* egal */ } }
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

    internal static async Task RunFfmpegAsync(string ffmpegPath, List<string> args, string purpose, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg could not be started.");
        var errTask = proc.StandardError.ReadToEndAsync();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new TimeoutException($"FFmpeg took too long ({purpose}).");
        }
        string err = (await errTask.ConfigureAwait(false)).Trim();
        _ = await outTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            if (err.Length > 1200) err = err[^1200..];
            throw new InvalidOperationException($"FFmpeg error ({purpose}, exit {proc.ExitCode}): {err}");
        }
    }
}
