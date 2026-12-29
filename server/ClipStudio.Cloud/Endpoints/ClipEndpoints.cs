using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Storage;
using ClipStudio.Core;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace ClipStudio.Cloud.Endpoints;

public static class ClipEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/v1/clips", UploadAsync);
        app.MapGet("/api/v1/clips", List);
        app.MapGet("/api/v1/clips/{id}", GetClip);
        app.MapMethods("/api/v1/clips/{id}/stream", new[] { "GET", "HEAD" }, Stream);
        app.MapGet("/api/v1/clips/{id}/thumb", Thumb);
        app.MapGet("/api/v1/clips/{id}/proxy", Proxy);
        app.MapPatch("/api/v1/clips/{id}", Patch);
        app.MapDelete("/api/v1/clips/{id}", Delete);
        app.MapPost("/api/v1/clips/{id}/restore", Restore);
    }

    private static async Task<IResult> UploadAsync(HttpContext ctx, CloudServices s)
    {
        var device = RequestAuth.AuthenticateDevice(s, ctx);
        if (device == null) return Errors.Unauthorized("Device token required.");

        long maxBytes = (long)Math.Max(1, s.Options.MaxUploadMb) * 1024L * 1024L;
        var bodyLimit = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = maxBytes;
        if (ctx.Request.ContentLength is long declared && declared > maxBytes)
            return Errors.Json(413, "too_large", $"Upload exceeds the {s.Options.MaxUploadMb} MB limit.");

        string? idHeader = ctx.Request.Headers["X-Clip-Id"].FirstOrDefault();
        string? fileNameHeader = ctx.Request.Headers["X-File-Name"].FirstOrDefault();
        string? clientSha = ctx.Request.Headers["X-Client-Sha256"].FirstOrDefault()?.Trim().ToLowerInvariant();

        string tmp = s.Store.NewTmpPath();
        bool keepTmp = false;
        long total = 0;
        string sha;
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
                try
                {
                    int read;
                    while ((read = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, buffer.Length), ctx.RequestAborted).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > maxBytes)
                            return Errors.Json(413, "too_large", $"Upload exceeds the {s.Options.MaxUploadMb} MB limit.");
                        hasher.AppendData(buffer, 0, read);
                        await fs.WriteAsync(buffer.AsMemory(0, read), ctx.RequestAborted).ConfigureAwait(false);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                sha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            }
            if (total == 0) return Errors.BadRequest("empty_body", "Upload body is empty.");
            if (!string.IsNullOrEmpty(clientSha) && !string.Equals(clientSha, sha, StringComparison.OrdinalIgnoreCase))
                return Errors.BadRequest("sha_mismatch", "Uploaded bytes do not match X-Client-Sha256.");

            var probed = await MkvProbe.ProbeAsync(s.Media.FfprobePath, tmp, ctx.RequestAborted).ConfigureAwait(false);
            if (probed == null) return Errors.BadRequest("invalid_media", "FFprobe could not read the uploaded file.");
            if (probed.VideoTracks <= 0) return Errors.BadRequest("no_video", "The uploaded file contains no video stream.");

            string tagId = GetTagValue(probed.ExtraJson, ClipTagNames.Id);
            string? rawId = !string.IsNullOrWhiteSpace(tagId) ? tagId : idHeader;
            if (!ClipStore.TryNormalizeClipId(rawId, out string clipId))
                return Errors.BadRequest("invalid_clip_id", "CLIPSTUDIO_ID tag (or X-Clip-Id header) must be 32 hex characters.");

            var existing = s.Clips.Get(clipId);
            if (existing != null && !existing.IsDeleted && string.Equals(existing.Sha256, sha, StringComparison.OrdinalIgnoreCase) && File.Exists(s.Store.ClipPath(clipId)))
            {
                // Idempotent re-upload: identical bytes are already stored.
                return Results.Json(Dtos.Clip(existing), statusCode: 200);
            }

            string now = CloudTime.NowIso();
            string? originalFileName = !string.IsNullOrWhiteSpace(fileNameHeader) ? SanitizeFileName(fileNameHeader) : probed.OriginalFileName;
            var record = new ClipRecord
            {
                Id = clipId,
                Title = probed.Title,
                RecordedUtc = CloudTime.ToIso(probed.RecordedAtUtc),
                RecordedOffsetMin = probed.RecordedOffsetMinutes,
                Duration = probed.DurationSeconds,
                Mode = probed.Mode,
                Source = probed.Source,
                Monitors = probed.Monitors,
                VideoTracks = probed.VideoTracks,
                AudioTracks = probed.AudioTracks,
                VideoTitles = probed.VideoTitles,
                AudioTitles = probed.AudioTitles,
                VideoCodec = probed.VideoCodec,
                AudioCodec = probed.AudioCodec,
                Encoder = probed.Encoder,
                Width = probed.Width,
                Height = probed.Height,
                Fps = probed.Fps,
                Bitrate = probed.BitrateMbps,
                SizeBytes = total,
                Sha256 = sha,
                DeviceId = device.Id,
                DeviceName = device.Name,
                OriginalFileName = originalFileName,
                MedalSourceId = probed.MedalSourceId,
                TagsJson = probed.ExtraJson,
                UploadedAt = now,
                UpdatedAt = now,
                Version = existing != null ? existing.Version + 1 : 1,
                PendingRetag = false,
                DeletedAt = null,
                PurgedAt = null,
                TrashPath = null
            };

            await s.Store.CommitFileAsync(tmp, s.Store.ClipPath(clipId), ctx.RequestAborted).ConfigureAwait(false);
            keepTmp = true;
            ClipStore.TryDeleteDir(s.Store.TrashDir(clipId));

            CleanupMedia(s, clipId);
            s.Clips.Save(record);
            s.Queue.Enqueue("thumbnail", clipId);

            var saved = s.Clips.Get(clipId)!;
            return Results.Json(Dtos.Clip(saved), statusCode: existing == null ? 201 : 200);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            return Errors.BadRequest("upload_aborted", "Upload was aborted.");
        }
        finally
        {
            if (!keepTmp) ClipStore.TryDeleteFile(tmp);
        }
    }

    private static IResult List(HttpContext ctx, CloudServices s)
    {
        var session = RequestAuth.AuthenticateCookie(s, ctx);
        var device = session == null ? RequestAuth.AuthenticateDevice(s, ctx) : null;
        if (session == null && device == null) return Errors.Unauthorized();

        string? since = ctx.Request.Query["since"].FirstOrDefault();
        string? deviceFilter = ctx.Request.Query["device"].FirstOrDefault();
        var page = s.Clips.List(since, deviceFilter);
        var payload = new
        {
            cursor = page.Cursor,
            clips = page.Clips.Select(Dtos.Clip).ToList(),
            deleted = page.Deleted.Select(c => new { id = c.Id, deletedAt = c.DeletedAt, updatedAt = c.UpdatedAt }).ToList()
        };
        string etag = "\"" + TokenService.Sha256Hex((page.Cursor ?? "") + "|" + page.Clips.Count + "|" + page.Deleted.Count + "|" + (page.Cursor == null ? "" : page.Clips.LastOrDefault()?.Id ?? "")) + "\"";
        ctx.Response.Headers.ETag = etag;
        ctx.Response.Headers.CacheControl = "no-store";
        string? inm = ctx.Request.Headers.IfNoneMatch.FirstOrDefault();
        if (!string.IsNullOrEmpty(inm) && inm.Split(',').Any(t => t.Trim() == etag)) return Results.StatusCode(304);
        return Results.Json(payload);
    }

    private static IResult GetClip(HttpContext ctx, CloudServices s, string id)
    {
        var session = RequestAuth.AuthenticateCookie(s, ctx);
        var device = session == null ? RequestAuth.AuthenticateDevice(s, ctx) : null;
        if (session == null && device == null) return Errors.Unauthorized();

        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        if (clip.IsDeleted)
        {
            if (session != null && JsonBody.QueryBool(ctx, "includeDeleted")) return Results.Json(Dtos.Clip(clip));
            return Errors.Gone();
        }
        return Results.Json(Dtos.Clip(clip));
    }

    private static IResult Stream(HttpContext ctx, CloudServices s, string id)
    {
        var session = RequestAuth.AuthenticateCookie(s, ctx);
        var device = session == null ? RequestAuth.AuthenticateDevice(s, ctx) : null;
        if (session == null && device == null) return Errors.Unauthorized();

        var clip = s.Clips.Get(id);
        if (clip == null || clip.IsDeleted) return Errors.NotFound("Clip not found.");
        string path = s.Store.ClipPath(clip.Id);
        if (!File.Exists(path)) return Errors.NotFound("Clip file is not available.");

        var etag = new EntityTagHeaderValue("\"" + clip.Sha256 + "\"");
        return Results.File(path, "video/x-matroska", enableRangeProcessing: true, lastModified: File.GetLastWriteTimeUtc(path), entityTag: etag);
    }

    private static async Task<IResult> Thumb(HttpContext ctx, CloudServices s, string id)
    {
        var session = RequestAuth.AuthenticateCookie(s, ctx);
        var device = session == null ? RequestAuth.AuthenticateDevice(s, ctx) : null;
        if (session == null && device == null) return Errors.Unauthorized();
        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        return await MediaEndpoints.ServeThumbAsync(s, ctx, clip, shareMode: false).ConfigureAwait(false);
    }

    private static async Task<IResult> Proxy(HttpContext ctx, CloudServices s, string id)
    {
        var session = RequestAuth.AuthenticateCookie(s, ctx);
        var device = session == null ? RequestAuth.AuthenticateDevice(s, ctx) : null;
        if (session == null && device == null) return Errors.Unauthorized();
        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        if (clip.IsDeleted) return Errors.Gone();
        return await MediaEndpoints.ServeProxyAsync(s, ctx, clip,
            JsonBody.QueryInt(ctx, "vt"), JsonBody.QueryInt(ctx, "at"),
            JsonBody.QueryBool(ctx, "status"), JsonBody.QueryBool(ctx, "retry"), shareMode: false).ConfigureAwait(false);
    }

    private static async Task<IResult> Patch(HttpContext ctx, CloudServices s, string id)
    {
        var auth = RequestAuth.RequireDeviceOrCookie(s, ctx, csrfForCookie: true);
        if (!auth.Ok) return auth.Error!;

        var req = await JsonBody.ReadAsync<PatchClipRequest>(ctx).ConfigureAwait(false);
        string title = (req?.Title ?? string.Empty).Trim();
        if (title.Length == 0 || title.Length > 200) return Errors.BadRequest("invalid_title", "Title must be 1-200 characters.");

        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        if (clip.IsDeleted) return Errors.Gone();

        string now = CloudTime.NowIso();
        s.Clips.UpdateTitle(clip.Id, title, now);
        s.Queue.EnqueueIfAbsent("retag", clip.Id);
        return Results.Json(Dtos.Clip(s.Clips.Get(clip.Id)!));
    }

    private static IResult Delete(HttpContext ctx, CloudServices s, string id)
    {
        var auth = RequestAuth.RequireDeviceOrCookie(s, ctx, csrfForCookie: true);
        if (!auth.Ok) return auth.Error!;

        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        if (clip.IsDeleted) return Results.NoContent();

        string now = CloudTime.NowIso();
        // Tombstone first, then move files and drop derived media/shares.
        s.Clips.MarkDeleted(clip.Id, now, s.Store.TrashDir(clip.Id));
        s.Shares.RevokeAllForClip(clip.Id, now);
        CleanupMedia(s, clip.Id);
        s.Jobs.CancelForClip(clip.Id, now);
        try
        {
            string clipDir = s.Store.ClipDir(clip.Id);
            if (Directory.Exists(clipDir)) ClipStore.MoveDirectory(clipDir, s.Store.TrashDir(clip.Id));
        }
        catch (Exception ex)
        {
            // Keep the tombstone; the cleanup worker will purge leftovers later.
            s.ServiceLogger.LogWarning(ex, "Could not move deleted clip {ClipId} to trash.", clip.Id);
        }
        return Results.NoContent();
    }

    private static IResult Restore(HttpContext ctx, CloudServices s, string id)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;

        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        if (!clip.IsDeleted) return Results.Json(Dtos.Clip(clip));
        if (clip.IsPurged) return Errors.Json(410, "purged", "The clip was already purged from the trash.");
        string trashDir = s.Store.TrashDir(clip.Id);
        if (!Directory.Exists(trashDir) || !File.Exists(Path.Combine(trashDir, clip.Id + ".mkv")))
            return Errors.Json(410, "purged", "The clip file is no longer in the trash.");

        ClipStore.MoveDirectory(trashDir, s.Store.ClipDir(clip.Id));
        string now = CloudTime.NowIso();
        s.Clips.Restore(clip.Id, now);
        // Drop any stale failed-thumbnail row (e.g. from a job interrupted by delete) before queueing the rebuild.
        s.Clips.DeleteThumbRow(clip.Id);
        s.Queue.Enqueue("thumbnail", clip.Id);
        return Results.Json(Dtos.Clip(s.Clips.Get(clip.Id)!));
    }

    private static void CleanupMedia(CloudServices s, string clipId)
    {
        foreach (var file in s.Store.ListClipMediaFiles(clipId)) ClipStore.TryDeleteFile(file);
        s.Clips.DeleteThumbRow(clipId);
        s.Clips.DeleteProxiesForClip(clipId);
    }

    private static string GetTagValue(string tagsJson, string key)
    {
        try
        {
            var tags = JsonSerializer.Deserialize<Dictionary<string, string>>(tagsJson);
            if (tags == null) return string.Empty;
            foreach (var kv in tags)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value ?? string.Empty;
            }
        }
        catch (JsonException) { /* ignore malformed tags */ }
        return string.Empty;
    }

    private static string? SanitizeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string name = raw.Replace('\\', '/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        name = new string(name.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (name.Length > 255) name = name[..255];
        return name.Length == 0 ? null : name;
    }

    public sealed class PatchClipRequest
    {
        public string? Title { get; set; }
    }
}
