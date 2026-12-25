using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Storage;
using ClipStudio.Core;

namespace ClipStudio.Cloud.Media;

/// <summary>Stream-copy MKV remux that writes a new title into the Matroska tags and atomically replaces the file.</summary>
public sealed class Retagger
{
    private readonly ClipRepository _clips;
    private readonly ClipStore _store;
    private readonly MediaTools _media;
    private readonly ILogger<Retagger> _log;

    public Retagger(ClipRepository clips, ClipStore store, MediaTools media, ILogger<Retagger> log)
    {
        _clips = clips;
        _store = store;
        _media = media;
        _log = log;
    }

    public async Task<bool> RetagAsync(string clipId, CancellationToken ct)
    {
        var clip = _clips.Get(clipId);
        if (clip == null || clip.IsDeleted) return true; // deleted/vanished: nothing to retag
        string input = _store.ClipPath(clipId);
        if (!File.Exists(input))
        {
            _log.LogWarning("Retag: clip file missing for {ClipId}", clipId);
            return false;
        }
        string tmp = input + ".retag.tmp";
        try
        {
            ClipStore.TryDeleteFile(tmp);
            var args = new List<string>
            {
                "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
                "-i", input,
                "-map", "0", "-c", "copy", "-map_metadata", "0", "-map_chapters", "0",
                "-metadata", "title=" + clip.Title,
                "-metadata", ClipTagNames.Title + "=" + clip.Title,
                "-f", "matroska", tmp
            };
            var result = await FfmpegRunner.RunAsync(_media.FfmpegPath, args, TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);
            if (!result.Success || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
            {
                _log.LogWarning("Retag failed for {ClipId}: {Error}", clipId, Tail(result.StandardError));
                ClipStore.TryDeleteFile(tmp);
                return false;
            }
            File.Move(tmp, input, overwrite: true);
            string sha = await ClipStore.Sha256FileAsync(input, ct).ConfigureAwait(false);
            long size = new FileInfo(input).Length;
            _clips.MarkRetagged(clipId, size, sha, CloudTime.NowIso());
            _log.LogInformation("Retagged clip {ClipId} to title '{Title}'", clipId, clip.Title);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            ClipStore.TryDeleteFile(tmp);
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Retag exception for {ClipId}", clipId);
            ClipStore.TryDeleteFile(tmp);
            return false;
        }
    }

    private static string Tail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "ffmpeg failed";
        string t = text.Trim();
        return t.Length > 400 ? t[^400..] : t;
    }
}
