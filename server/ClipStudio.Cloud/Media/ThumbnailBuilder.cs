using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Storage;
using ClipStudio.Core;

namespace ClipStudio.Cloud.Media;

/// <summary>Generates a 480px-wide JPEG thumbnail for a clip (first video track).</summary>
public sealed class ThumbnailBuilder
{
    private readonly ClipRepository _clips;
    private readonly ClipStore _store;
    private readonly MediaTools _media;
    private readonly ILogger<ThumbnailBuilder> _log;

    public ThumbnailBuilder(ClipRepository clips, ClipStore store, MediaTools media, ILogger<ThumbnailBuilder> log)
    {
        _clips = clips;
        _store = store;
        _media = media;
        _log = log;
    }

    /// <summary>Builds/refreshes the thumbnail for the clip's current version. Returns true when ready.</summary>
    public async Task<bool> BuildAsync(string clipId, CancellationToken ct)
    {
        var clip = _clips.Get(clipId);
        if (clip == null || clip.IsDeleted) return false;
        string input = _store.ClipPath(clipId);
        if (!File.Exists(input))
        {
            _clips.UpsertThumb(clipId, "failed", null, 0, 0, "clip file missing", CloudTime.NowIso());
            return false;
        }
        string target = _store.ThumbPath(clipId, clip.Version);
        // Unique temp name: the background worker and a lazy /thumb request may build the same thumbnail concurrently.
        string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp.jpg";
        try
        {
            double seek = clip.Duration > 0 ? Math.Min(1.0, clip.Duration * 0.2) : 0;
            var args = MediaCommands.ThumbnailArgs(input, 0, seek, tmp, 480);
            var result = await FfmpegRunner.RunAsync(_media.FfmpegPath, args, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
            if (!result.Success || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
            {
                string err = string.IsNullOrWhiteSpace(result.StandardError) ? "ffmpeg failed" : result.StandardError.Trim();
                _clips.UpsertThumb(clipId, "failed", null, 0, 0, err, CloudTime.NowIso());
                return false;
            }
            File.Move(tmp, target, overwrite: true);
            // Remove thumbnails of older clip versions.
            foreach (var old in Directory.EnumerateFiles(_store.ThumbsDir, clipId + "_*"))
            {
                if (old.EndsWith(".tmp.jpg", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(Path.GetFileName(old), Path.GetFileName(target), StringComparison.OrdinalIgnoreCase)) ClipStore.TryDeleteFile(old);
            }
            int height = clip.Width > 0 && clip.Height > 0 ? (int)Math.Round(480.0 * clip.Height / clip.Width / 2) * 2 : 270;
            _clips.UpsertThumb(clipId, "ready", Path.GetFileName(target), 480, height, null, CloudTime.NowIso());
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            ClipStore.TryDeleteFile(tmp);
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Thumbnail failed for {ClipId}", clipId);
            ClipStore.TryDeleteFile(tmp);
            _clips.UpsertThumb(clipId, "failed", null, 0, 0, ex.Message, CloudTime.NowIso());
            return false;
        }
    }
}
