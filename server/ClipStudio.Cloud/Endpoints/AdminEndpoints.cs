using System.Text.Json;
using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Storage;
using ClipStudio.Core;

namespace ClipStudio.Cloud.Endpoints;

public static class AdminEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/admin/storage", Storage);
        app.MapPost("/api/v1/admin/reindex", ReindexAsync);
        app.MapPost("/api/v1/admin/cache/clear", ClearCacheAsync);
        app.MapPost("/api/v1/admin/trash/empty", EmptyTrash);
        app.MapPost("/api/v1/admin/password", ChangePasswordAsync);
        app.MapPost("/api/v1/admin/sessions/revoke-all", RevokeAllSessions);
    }

    private static IResult Storage(HttpContext ctx, CloudServices s)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: false);
        if (error != null) return error;

        long trashBytes = ClipStore.DirectorySize(s.Store.TrashRoot);
        long clipsBytes = Math.Max(0, ClipStore.DirectorySize(s.Store.ClipsRoot) - trashBytes);
        long dbBytes = new[] { s.Db.DbPath, s.Db.DbPath + "-wal", s.Db.DbPath + "-shm" }.Sum(p => { try { return File.Exists(p) ? new FileInfo(p).Length : 0; } catch { return 0; } });
        var page = s.Clips.List(null, null);
        int proxiesReady = s.Clips.ListAllProxies().Count(p => p.State == "ready");
        return Results.Json(new
        {
            clipsBytes,
            trashBytes,
            thumbsBytes = ClipStore.DirectorySize(s.Store.ThumbsDir),
            proxiesBytes = ClipStore.DirectorySize(s.Store.ProxiesDir),
            tmpBytes = ClipStore.DirectorySize(s.Store.TmpDir),
            dbBytes,
            clipsFreeBytes = ClipStore.GetFreeBytes(s.Store.ClipsRoot),
            appFreeBytes = ClipStore.GetFreeBytes(s.Store.AppRoot),
            clipsCount = page.Clips.Count,
            trashCount = page.Deleted.Count(c => !c.IsPurged),
            deletedCount = page.Deleted.Count,
            proxiesCount = proxiesReady
        });
    }

    private static async Task<IResult> ReindexAsync(HttpContext ctx, CloudServices s)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;

        int added = 0, updated = 0, skipped = 0;
        var errors = new List<string>();
        if (!Directory.Exists(s.Store.ClipsRoot)) return Results.Json(new { ok = true, indexed = 0, added = 0, updated = 0, skipped = 0, errors });

        foreach (var dir in Directory.EnumerateDirectories(s.Store.ClipsRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string id = Path.GetFileName(dir);
            if (id.StartsWith('.') || id.StartsWith("_", StringComparison.Ordinal)) continue;
            if (!ClipStore.IsSafeId(id))
            {
                skipped++;
                errors.Add($"Skipped folder with unsafe name: {id}");
                continue;
            }
            string[] mkv = Directory.GetFiles(dir, "*.mkv", SearchOption.TopDirectoryOnly);
            if (mkv.Length == 0) { skipped++; continue; }
            string path = mkv[0];
            try
            {
                var probed = await MkvProbe.ProbeAsync(s.Media.FfprobePath, path, ctx.RequestAborted).ConfigureAwait(false);
                if (probed == null)
                {
                    skipped++;
                    errors.Add($"Could not probe {id}: invalid media");
                    continue;
                }
                string sha = await ClipStore.Sha256FileAsync(path, ctx.RequestAborted).ConfigureAwait(false);
                long size = new FileInfo(path).Length;
                string now = CloudTime.NowIso();
                var existing = s.Clips.Get(id);
                var rec = new ClipRecord
                {
                    Id = id,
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
                    SizeBytes = size,
                    Sha256 = sha,
                    DeviceId = existing?.DeviceId,
                    DeviceName = existing != null ? existing.DeviceName : "unknown",
                    OriginalFileName = probed.OriginalFileName ?? existing?.OriginalFileName,
                    MedalSourceId = probed.MedalSourceId,
                    TagsJson = probed.ExtraJson,
                    UploadedAt = existing?.UploadedAt ?? now,
                    UpdatedAt = now,
                    Version = existing?.Version ?? 1,
                    PendingRetag = existing?.PendingRetag ?? false,
                    // Never resurrect tombstones just because a folder still exists (e.g. a failed trash move).
                    DeletedAt = existing?.DeletedAt,
                    PurgedAt = existing?.PurgedAt,
                    TrashPath = existing?.TrashPath
                };
                s.Clips.Save(rec);
                if (existing == null) added++; else updated++;
                s.Queue.EnqueueIfAbsent("thumbnail", id);
            }
            catch (Exception ex)
            {
                skipped++;
                errors.Add($"Error indexing {id}: {ex.Message}");
            }
        }
        return Results.Json(new { ok = true, indexed = added + updated, added, updated, skipped, errors });
    }

    private static async Task<IResult> ClearCacheAsync(HttpContext ctx, CloudServices s)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        var req = await JsonBody.ReadAsync<ClearCacheRequest>(ctx).ConfigureAwait(false);
        string what = (req?.What ?? string.Empty).Trim().ToLowerInvariant();
        if (what is not ("proxies" or "thumbs" or "tmp" or "all"))
            return Errors.BadRequest("invalid_request", "what must be one of: proxies, thumbs, tmp, all.");

        var cleared = new List<string>();
        long freed = 0;
        if (what is "proxies" or "all")
        {
            freed += ClearDirectory(s.Store.ProxiesDir, skipFreshTmp: true);
            s.Clips.DeleteAllProxyRows();
            cleared.Add("proxies");
        }
        if (what is "thumbs" or "all")
        {
            freed += ClearDirectory(s.Store.ThumbsDir, skipFreshTmp: false);
            s.Clips.DeleteAllThumbRows();
            cleared.Add("thumbs");
        }
        if (what is "tmp" or "all")
        {
            freed += ClearDirectory(s.Store.TmpDir, skipFreshTmp: false);
            cleared.Add("tmp");
        }
        return Results.Json(new { ok = true, cleared, bytesFreed = freed });
    }

    private static long ClearDirectory(string dir, bool skipFreshTmp)
    {
        long freed = 0;
        if (!Directory.Exists(dir)) return 0;
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            try
            {
                if (skipFreshTmp && file.EndsWith(".tmp.mp4", StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddMinutes(-10)) continue;
                long size = new FileInfo(file).Length;
                File.Delete(file);
                freed += size;
            }
            catch { /* file in use: skip */ }
        }
        return freed;
    }

    private static IResult EmptyTrash(HttpContext ctx, CloudServices s)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        string now = CloudTime.NowIso();
        int purged = 0;
        foreach (var c in s.Clips.List(null, null).Deleted)
        {
            if (c.IsPurged) continue;
            ClipStore.TryDeleteDir(s.Store.TrashDir(c.Id));
            s.Clips.MarkPurged(c.Id, now);
            s.Jobs.CancelForClip(c.Id, now);
            purged++;
        }
        try
        {
            if (Directory.Exists(s.Store.TrashRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(s.Store.TrashRoot)) ClipStore.TryDeleteDir(dir);
            }
        }
        catch { /* best effort */ }
        return Results.Json(new { ok = true, purged });
    }

    private static async Task<IResult> ChangePasswordAsync(HttpContext ctx, CloudServices s)
    {
        var (session, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        var req = await JsonBody.ReadAsync<ChangePasswordRequest>(ctx).ConfigureAwait(false);
        if (req == null || string.IsNullOrEmpty(req.CurrentPassword) || string.IsNullOrEmpty(req.NewPassword))
            return Errors.BadRequest("invalid_request", "Current and new password are required.");
        var user = s.Users.FindByUsername(session!.Username);
        if (user == null || !PasswordHasher.Verify(req.CurrentPassword, user.PasswordHash))
            return Errors.Json(401, "invalid_password", "Current password is incorrect.");
        if (req.NewPassword.Length < 12) return Errors.BadRequest("weak_password", "The new password must be at least 12 characters long.");
        if (req.NewPassword == req.CurrentPassword) return Errors.BadRequest("weak_password", "The new password must be different from the current password.");

        s.Users.UpdatePassword(user.Id, PasswordHasher.Hash(req.NewPassword));
        s.Sessions.DeleteAllExcept(session.SessionId);
        return Results.NoContent();
    }

    private static IResult RevokeAllSessions(HttpContext ctx, CloudServices s)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        s.Sessions.DeleteAllExcept(null);
        RequestAuth.DeleteCookie(ctx, s.Options, RequestAuth.SessionCookie);
        return Results.NoContent();
    }

    public sealed class ClearCacheRequest
    {
        public string? What { get; set; }
    }

    public sealed class ChangePasswordRequest
    {
        public string? CurrentPassword { get; set; }
        public string? NewPassword { get; set; }
    }
}
