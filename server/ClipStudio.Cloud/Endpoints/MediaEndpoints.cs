using System.Text.Json;
using ClipStudio.Cloud.Data;
using ClipStudio.Core;

namespace ClipStudio.Cloud.Endpoints;

/// <summary>Shared thumbnail and browser-proxy serving logic for admin API and public share routes.</summary>
public static class MediaEndpoints
{
    public static int ResolveAudioTrack(ClipRecord clip, int? requested)
    {
        if (clip.AudioTracks <= 0) return -1;
        if (requested.HasValue && requested.Value >= 0 && requested.Value < clip.AudioTracks) return requested.Value;
        var titles = LibraryClip.SplitTitles(clip.AudioTitles);
        for (int i = 0; i < titles.Length && i < clip.AudioTracks; i++)
        {
            if (titles[i].Equals("Mix", StringComparison.OrdinalIgnoreCase)) return i;
        }
        return 0;
    }

    public static async Task<IResult> ServeProxyAsync(CloudServices s, HttpContext ctx, ClipRecord clip, int? vtParam, int? atParam, bool statusOnly, bool retry, bool shareMode)
    {
        if (clip.IsDeleted || clip.VideoTracks <= 0) return Errors.NotFound("Clip or video stream not available.");
        int vt = vtParam ?? 0;
        if (vt < 0 || vt >= clip.VideoTracks) vt = 0;
        int at = ResolveAudioTrack(clip, atParam);

        var row = s.Clips.GetProxy(clip.Id, vt, at);
        string? filePath = null;
        if (row != null && row.State == "ready" && !string.IsNullOrEmpty(row.FileName))
        {
            string candidate = Path.Combine(s.Store.ProxiesDir, Path.GetFileName(row.FileName));
            if (File.Exists(candidate)) filePath = candidate;
            else
            {
                s.Clips.DeleteProxy(clip.Id, vt, at);
                row = null;
            }
        }

        if (row != null && row.State == "ready" && filePath != null)
        {
            if (statusOnly) return Results.Json(new { state = "ready", progress = 100.0 });
            s.Clips.TouchProxy(clip.Id, vt, at, CloudTime.NowIso());
            if (shareMode) ctx.Response.Headers.CacheControl = "private, no-store";
            return Results.File(filePath, "video/mp4", enableRangeProcessing: true, lastModified: File.GetLastWriteTimeUtc(filePath));
        }

        if (row != null && (row.State == "queued" || row.State == "running"))
            return Results.Json(new { state = row.State, progress = row.Progress }, statusCode: 202);

        if (row != null && row.State == "failed" && !retry)
            return Results.Json(new { state = "failed", progress = 0.0, error = row.Error ?? "Preview generation failed." }, statusCode: 202);

        // No proxy yet (or explicit retry of a failed one): queue the job and return 202.
        s.Clips.QueueProxy(clip.Id, vt, at, CloudTime.NowIso());
        s.Queue.Enqueue("proxy", clip.Id, JsonSerializer.Serialize(new { vt, at, version = clip.Version }));
        return Results.Json(new { state = "queued", progress = 0.0 }, statusCode: 202);
    }

    public static async Task<IResult> ServeThumbAsync(CloudServices s, HttpContext ctx, ClipRecord clip, bool shareMode)
    {
        if (clip.IsDeleted) return Errors.NotFound("Clip was deleted.");
        var thumb = s.Clips.GetThumb(clip.Id);
        string? path = null;
        if (thumb != null && thumb.State == "ready" && !string.IsNullOrEmpty(thumb.FileName))
        {
            string candidate = Path.Combine(s.Store.ThumbsDir, Path.GetFileName(thumb.FileName));
            if (File.Exists(candidate)) path = candidate;
        }
        if (path == null)
        {
            // Negative cache: do not spawn FFmpeg on every request for a clip whose thumbnail recently failed.
            if (thumb != null && thumb.State == "failed" &&
                CloudTime.Parse(thumb.CreatedAt) is { } failedAt && failedAt > DateTimeOffset.UtcNow.AddMinutes(-5))
                return Errors.NotFound("Thumbnail not available.");
            await s.Thumbs.BuildAsync(clip.Id, ctx.RequestAborted).ConfigureAwait(false);
            // Re-check the file even if our build returned false: a concurrent build may have just completed it.
            string candidate = s.Store.ThumbPath(clip.Id, clip.Version);
            if (File.Exists(candidate)) path = candidate;
        }
        if (path == null) return Errors.NotFound("Thumbnail not available.");
        ctx.Response.Headers.CacheControl = shareMode ? "private, no-store" : "private, max-age=86400";
        return Results.File(path, "image/jpeg");
    }
}
