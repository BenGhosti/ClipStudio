using System.Globalization;

namespace ClipStudio.Core;

/// <summary>Eine Audio-Spur im Mixer (Index = n-ter Audio-Stream der MKV, also 0:a:Index).</summary>
public sealed record AudioMixStem(int StreamIndex, double Gain, bool Enabled = true);

/// <summary>
/// FFmpeg-Argumente für Vorschau-Wiedergabe (rohe BGRA-Frames / PCM-Audio auf stdout), Vorschaubilder und Audio-Mix.
/// Optionales <c>inputHeaders</c> (z. B. "Authorization: Bearer ...\r\n") wird vor <c>-i</c> eingefügt, damit
/// FFmpeg auch Cloud-Streams (HTTP mit Device-Token) lesen kann.
/// </summary>
public static class MediaCommands
{
    private static string Sec(double seconds) => Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture);
    private static string Gain(double g) => Math.Clamp(g, 0, 2.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static void AddInput(List<string> args, string input, string? inputHeaders)
    {
        if (!string.IsNullOrEmpty(inputHeaders)) { args.Add("-headers"); args.Add(inputHeaders); }
        // Explicit certificate verification for https:// inputs (system trust store).
        if (!string.IsNullOrWhiteSpace(input) && input.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-tls_verify");
            args.Add("1");
        }
        args.Add("-i"); args.Add(input);
    }

    /// <summary>Vorschaubild (JPEG) an Position <paramref name="seekSeconds"/> des Clips.</summary>
    public static List<string> ThumbnailArgs(string input, int videoStreamIndex, double seekSeconds, string outputPath, int width = 480, string? inputHeaders = null)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Sec(seekSeconds) };
        AddInput(args, input, inputHeaders);
        args.AddRange([
            "-map", $"0:v:{Math.Max(0, videoStreamIndex)}", "-frames:v", "1",
            "-vf", $"scale={Math.Max(16, width)}:-2:flags=bicubic",
            "-q:v", "4", "-f", "image2", "-update", "1", outputPath
        ]);
        return args;
    }

    /// <summary>Stiller Video-Stream als rohe BGRA-Frames (width×height, 4 Bytes/Pixel) auf stdout.</summary>
    public static List<string> PreviewVideoArgs(string input, int videoStreamIndex, int width, int height, double startSeconds, double fps = 24, string? inputHeaders = null)
    {
        width = Math.Max(2, width);
        height = Math.Max(2, height);
        string vf = $"scale={width}:{height}:force_original_aspect_ratio=decrease," +
                    $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=0x0a0e14,setsar=1";
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Sec(startSeconds) };
        AddInput(args, input, inputHeaders);
        args.AddRange([
            "-map", $"0:v:{Math.Max(0, videoStreamIndex)}", "-an", "-sn", "-dn",
            "-vf", vf,
            "-r", fps.ToString("0.###", CultureInfo.InvariantCulture),
            "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"
        ]);
        return args;
    }

    /// <summary>
    /// Spuren für die stumme/tonhaltige Hover-Vorschau: ClipStudio-Master haben auf Spur 0 den fertigen Mix
    /// (dann nur diese), Medal-Multi-Track-Clips (Game/Mikrofon/Discord …) werden komplett gemischt.
    /// </summary>
    public static List<AudioMixStem> BuildPreviewStems(LibraryClip clip, double gain = 0.8)
    {
        var stems = new List<AudioMixStem>();
        if (clip.AudioTracks <= 0) return stems;
        var titles = clip.GetAudioTitleList();
        // ClipStudio-Master: Spur 0 = "Mix"; Medal-Importe: Spur 0 = "All Audio" (fertiger Gesamtmix). In beiden Fällen
        // nur diese eine Spur für die Vorschau nutzen, statt den Mix UND die Einzelspuren gleichzeitig abzuspielen.
        bool firstIsMix = titles.Length > 0 && IsMixTrackTitle(titles[0]);
        if (firstIsMix) { stems.Add(new AudioMixStem(0, gain, true)); return stems; }
        for (int i = 0; i < clip.AudioTracks; i++) stems.Add(new AudioMixStem(i, gain, true));
        return stems;
    }

    /// <summary>True for track names that already contain the complete mix of all audio ("Mix", "All Audio").</summary>
    public static bool IsMixTrackTitle(string? title)
    {
        string t = (title ?? string.Empty).Trim();
        return t.Equals("Mix", StringComparison.OrdinalIgnoreCase) ||
               t.Equals("All Audio", StringComparison.OrdinalIgnoreCase) ||
               t.Equals("All", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gemischtes Audio (alle aktiven Spuren mit Gain) als 48-kHz-Stereo-s16le auf stdout.</summary>
    public static List<string> AudioMixArgs(string input, IReadOnlyList<AudioMixStem> stems, double startSeconds, string? inputHeaders = null)
    {
        var active = stems.Where(s => s.Enabled && s.Gain > 0.0001 && s.StreamIndex >= 0).ToList();
        if (active.Count == 0) throw new ArgumentException("At least one audio stem must be enabled.");
        string filter;
        if (active.Count == 1)
        {
            filter = $"[0:a:{active[0].StreamIndex}]volume={Gain(active[0].Gain)},alimiter=limit=0.98[mixout]";
        }
        else
        {
            var parts = new List<string>(active.Count + 1);
            for (int i = 0; i < active.Count; i++) parts.Add($"[0:a:{active[i].StreamIndex}]volume={Gain(active[i].Gain)}[a{i}]");
            string labels = string.Concat(Enumerable.Range(0, active.Count).Select(i => $"[a{i}]"));
            parts.Add($"{labels}amix=inputs={active.Count}:normalize=0:dropout_transition=0,alimiter=limit=0.98[mixout]");
            filter = string.Join(";", parts);
        }
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Sec(startSeconds) };
        AddInput(args, input, inputHeaders);
        args.AddRange([
            "-filter_complex", filter, "-map", "[mixout]", "-vn", "-sn", "-dn",
            "-f", "s16le", "-ac", "2", "-ar", "48000", "pipe:1"
        ]);
        return args;
    }
}
