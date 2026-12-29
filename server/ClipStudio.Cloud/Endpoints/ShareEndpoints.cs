using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Data;
using ClipStudio.Core;

namespace ClipStudio.Cloud.Endpoints;

public static class ShareEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/clips/{id}/shares", ListShares);
        app.MapPost("/api/v1/clips/{id}/shares", CreateShareAsync);
        app.MapDelete("/api/v1/clips/{id}/shares/{shareId}", RevokeShare);

        app.MapGet("/s/{token}", ServeSharePage);
        app.MapGet("/s/{token}/meta", Meta);
        app.MapPost("/s/{token}/unlock", UnlockAsync);
        app.MapGet("/s/{token}/thumb", ShareThumb);
        app.MapGet("/s/{token}/proxy", ShareProxy);
    }

    private sealed record Resolution(ShareRecord? Share, ClipRecord? Clip, bool NeedsPin, bool Unlocked)
    {
        public bool Gone => Share == null || Clip == null;
    }

    private static Resolution Resolve(CloudServices s, HttpContext ctx, string token)
    {
        var share = s.Shares.GetByTokenHash(TokenService.Sha256Hex(token));
        if (share == null || !string.IsNullOrEmpty(share.RevokedAt)) return new Resolution(null, null, false, false);
        if (share.ExpiresAt != null && CloudTime.Parse(share.ExpiresAt) <= DateTimeOffset.UtcNow) return new Resolution(null, null, false, false);
        var clip = s.Clips.Get(share.ClipId);
        if (clip == null || clip.IsDeleted || !File.Exists(s.Store.ClipPath(clip.Id))) return new Resolution(null, null, false, false);
        bool needsPin = !string.IsNullOrEmpty(share.PinHash);
        bool unlocked = !needsPin;
        if (needsPin && ctx.Request.Cookies.TryGetValue(RequestAuth.ShareCookie, out string? sessionToken) && !string.IsNullOrWhiteSpace(sessionToken))
            unlocked = s.Shares.IsShareUnlocked(share.Id, TokenService.Sha256Hex(sessionToken), CloudTime.NowIso());
        return new Resolution(share, clip, needsPin, unlocked);
    }

    private static object ShareDto(CloudServices s, ShareRecord sh)
    {
        string? token = TokenService.DecryptSecret(sh.TokenCipher, s.ShareKey);
        string url = token != null ? $"{s.BaseUrl}/s/{token}" : string.Empty;
        bool revoked = !string.IsNullOrEmpty(sh.RevokedAt);
        bool expired = !revoked && sh.ExpiresAt != null && CloudTime.Parse(sh.ExpiresAt) <= DateTimeOffset.UtcNow;
        return new
        {
            id = sh.Id,
            url,
            tokenPrefix = sh.TokenPrefix,
            createdAt = sh.CreatedAt,
            expiresAt = sh.ExpiresAt,
            hasPin = !string.IsNullOrEmpty(sh.PinHash),
            viewCount = sh.ViewCount,
            lastViewAt = sh.LastViewAt,
            revokedAt = sh.RevokedAt,
            status = revoked ? "revoked" : expired ? "expired" : "active"
        };
    }

    private static IResult ListShares(HttpContext ctx, CloudServices s, string id)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: false);
        if (error != null) return error;
        if (s.Clips.Get(id) == null) return Errors.NotFound("Clip not found.");
        var list = s.Shares.ListByClip(id).Select(sh => ShareDto(s, sh)).ToList();
        return Results.Json(list);
    }

    private static async Task<IResult> CreateShareAsync(HttpContext ctx, CloudServices s, string id)
    {
        var (session, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        var clip = s.Clips.Get(id);
        if (clip == null) return Errors.NotFound("Clip not found.");
        if (clip.IsDeleted) return Errors.Gone();

        var req = await JsonBody.ReadAsync<CreateShareRequest>(ctx).ConfigureAwait(false);
        if (req == null) return Errors.BadRequest("invalid_request", "Request body is missing.");
        if (req.ExpiresInDays.HasValue && (req.ExpiresInDays.Value < 1 || req.ExpiresInDays.Value > 3650))
            return Errors.BadRequest("invalid_expiry", "Expiry must be between 1 and 3650 days (or empty for never).");
        string? pin = string.IsNullOrWhiteSpace(req.Pin) ? null : req.Pin.Trim();
        if (pin != null && (pin.Length < 6 || pin.Length > 8 || pin.Any(char.IsWhiteSpace)))
            return Errors.BadRequest("invalid_pin", "PIN must be 6-8 characters without spaces.");

        var now = DateTimeOffset.UtcNow;
        string token = "css_" + TokenService.RandomToken(32);
        var share = new ShareRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            ClipId = id,
            TokenHash = TokenService.Sha256Hex(token),
            TokenPrefix = token[..12],
            TokenCipher = TokenService.EncryptSecret(token, s.ShareKey),
            CreatedAt = CloudTime.ToIso(now),
            CreatedBy = session!.Username,
            ExpiresAt = req.ExpiresInDays.HasValue ? CloudTime.ToIso(now.AddDays(req.ExpiresInDays.Value)) : null,
            PinHash = pin != null ? PasswordHasher.Hash(pin) : null
        };
        s.Shares.Insert(share);
        var saved = s.Shares.GetById(share.Id)!;
        return Results.Json(ShareDto(s, saved), statusCode: 201);
    }

    private static IResult RevokeShare(HttpContext ctx, CloudServices s, string id, string shareId)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        var share = s.Shares.GetById(shareId);
        if (share == null || !string.Equals(share.ClipId, id, StringComparison.Ordinal)) return Errors.NotFound("Share link not found.");
        string now = CloudTime.NowIso();
        s.Shares.Revoke(shareId, now);
        s.Shares.DeleteShareSessions(shareId);
        return Results.NoContent();
    }

    private static IResult ServeSharePage(HttpContext ctx, CloudServices s)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        string path = Path.Combine(AppContext.BaseDirectory, "wwwroot", "share.html");
        if (!File.Exists(path)) return Results.Content("<!doctype html><meta charset=\"utf-8\"><title>ClipStudio Cloud</title><p>Share page is not available.</p>", "text/html; charset=utf-8");
        return Results.File(path, "text/html; charset=utf-8");
    }

    private static IResult Meta(HttpContext ctx, CloudServices s, string token)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var r = Resolve(s, ctx, token);
        if (r.Gone) return Errors.Gone("Link no longer valid.");
        if (r.NeedsPin && !r.Unlocked)
            return Results.Json(new { error = "pin_required", message = "Enter the PIN to view this clip.", hasPin = true, instanceName = s.Options.InstanceName, brandColor = s.Options.BrandColor, hasLogo = File.Exists(Path.Combine(s.Store.BrandingDir, "logo.svg")) }, statusCode: 401);

        var share = r.Share!;
        var clip = r.Clip!;
        string now = CloudTime.NowIso();
        string ipHash = TokenService.Sha256Hex("view:" + RequestAuth.ClientIp(ctx, s.Options))[..32];
        s.Shares.IncrementView(share.Id, now, ipHash, ctx.Request.Headers.UserAgent.FirstOrDefault());
        return Results.Json(new
        {
            displayTitle = ClipTitles.DisplayTitle(clip.Title, clip.Monitors),
            title = clip.Title,
            deviceName = clip.DeviceName,
            recordedAtUtc = clip.RecordedUtc,
            recordedOffsetMin = clip.RecordedOffsetMin ?? 0,
            duration = clip.Duration,
            width = clip.Width,
            height = clip.Height,
            videoTracks = clip.VideoTracks,
            audioTracks = clip.AudioTracks,
            videoTitles = LibraryClip.SplitTitles(clip.VideoTitles),
            audioTitles = LibraryClip.SplitTitles(clip.AudioTitles),
            expiresAt = share.ExpiresAt,
            watermark = share.TokenPrefix,
            instanceName = s.Options.InstanceName,
            brandColor = s.Options.BrandColor,
            hasLogo = File.Exists(Path.Combine(s.Store.BrandingDir, "logo.svg"))
        });
    }

    private static async Task<IResult> UnlockAsync(HttpContext ctx, CloudServices s, string token)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var r = Resolve(s, ctx, token);
        if (r.Gone) return Errors.Gone("Link no longer valid.");
        if (!r.NeedsPin || r.Unlocked) return Results.Json(new { ok = true });

        var req = await JsonBody.ReadAsync<UnlockRequest>(ctx).ConfigureAwait(false);
        string pin = req?.Pin?.Trim() ?? string.Empty;
        string key = "pin:" + RequestAuth.ClientIp(ctx, s.Options) + ":" + r.Share!.Id;
        // Secondary global bucket per share: stops distributed guessing from rotating IPs against a short PIN.
        string shareKey = "pinshare:" + r.Share.Id;
        if (s.PinLimiter.IsLocked(key, out var retry) || s.PinLimiter.IsLocked(shareKey, out retry))
            return Errors.TooMany($"Too many PIN attempts. Try again in {Math.Ceiling(retry.TotalSeconds)} seconds.");
        if (pin.Length == 0 || !PasswordHasher.Verify(pin, r.Share.PinHash))
        {
            bool locked = s.PinLimiter.Fail(key, 5, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
            bool shareLocked = s.PinLimiter.Fail(shareKey, 25, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
            return locked || shareLocked ? Errors.TooMany("Too many PIN attempts. Try again later.") : Errors.Json(401, "invalid_pin", "Incorrect PIN.");
        }
        s.PinLimiter.Reset(key);
        var now = DateTimeOffset.UtcNow;
        string sessionToken = TokenService.RandomToken(32);
        s.Shares.CreateShareSession(Guid.NewGuid().ToString("N"), r.Share.Id, TokenService.Sha256Hex(sessionToken), CloudTime.NowIso(), CloudTime.ToIso(now.AddHours(12)));
        RequestAuth.AppendCookie(ctx, s.Options, RequestAuth.ShareCookie, sessionToken, now.AddHours(12), TimeSpan.FromHours(12));
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> ShareThumb(HttpContext ctx, CloudServices s, string token)
    {
        var r = Resolve(s, ctx, token);
        if (r.Gone) return Errors.Gone("Link no longer valid.");
        if (r.NeedsPin && !r.Unlocked) return Errors.Json(401, "pin_required", "PIN required.");
        return await MediaEndpoints.ServeThumbAsync(s, ctx, r.Clip!, shareMode: true).ConfigureAwait(false);
    }

    private static async Task<IResult> ShareProxy(HttpContext ctx, CloudServices s, string token)
    {
        var r = Resolve(s, ctx, token);
        if (r.Gone) return Errors.Gone("Link no longer valid.");
        if (r.NeedsPin && !r.Unlocked) return Errors.Json(401, "pin_required", "PIN required.");
        return await MediaEndpoints.ServeProxyAsync(s, ctx, r.Clip!,
            JsonBody.QueryInt(ctx, "vt"), JsonBody.QueryInt(ctx, "at"),
            JsonBody.QueryBool(ctx, "status"), JsonBody.QueryBool(ctx, "retry"), shareMode: true).ConfigureAwait(false);
    }

    public sealed class CreateShareRequest
    {
        public int? ExpiresInDays { get; set; }
        public string? Pin { get; set; }
    }

    public sealed class UnlockRequest
    {
        public string? Pin { get; set; }
    }
}
