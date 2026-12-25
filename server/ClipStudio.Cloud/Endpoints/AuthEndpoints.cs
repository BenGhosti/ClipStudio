using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Storage;

namespace ClipStudio.Cloud.Endpoints;

public static class AuthEndpoints
{
    private static readonly string DummyHash = PasswordHasher.Hash("clipstudio-dummy-password-never-used");

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/health", (CloudServices s) =>
        {
            long clipsBytes = Math.Max(0, ClipStore.DirectorySize(s.Store.ClipsRoot) - ClipStore.DirectorySize(s.Store.TrashRoot));
            return Results.Json(new
            {
                status = "ok",
                version = s.Version,
                instanceName = s.Options.InstanceName,
                brandColor = s.Options.BrandColor,
                hasLogo = File.Exists(Path.Combine(s.Store.BrandingDir, "logo.svg")),
                clips = s.Clips.CountActive(),
                storage = new
                {
                    clipsFreeBytes = ClipStore.GetFreeBytes(s.Store.ClipsRoot),
                    clipsBytes,
                    appFreeBytes = ClipStore.GetFreeBytes(s.Store.AppRoot)
                }
            });
        });

        app.MapPost("/api/auth/login", async (HttpContext ctx, CloudServices s) =>
        {
            var req = await JsonBody.ReadAsync<LoginRequest>(ctx).ConfigureAwait(false);
            if (req == null || string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
                return Errors.BadRequest("invalid_request", "Username and password are required.");

            string ip = RequestAuth.ClientIp(ctx);
            if (s.LoginLimiter.IsLocked(ip, out var retry))
                return Errors.TooMany($"Too many login attempts. Try again in {Math.Ceiling(retry.TotalSeconds)} seconds.");

            var user = s.Users.FindByUsername(req.Username.Trim());
            bool valid = PasswordHasher.Verify(req.Password, user?.PasswordHash ?? DummyHash) && user != null;
            if (!valid)
            {
                bool locked = s.LoginLimiter.Fail(ip, 10, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30));
                return locked
                    ? Errors.TooMany("Too many login attempts. Try again later.")
                    : Errors.Json(401, "invalid_credentials", "Invalid username or password.");
            }

            s.LoginLimiter.Reset(ip);
            string token = TokenService.RandomToken(32);
            string csrf = TokenService.RandomToken(32);
            var now = DateTimeOffset.UtcNow;
            string nowIso = CloudTime.NowIso();
            s.Sessions.Create(Guid.NewGuid().ToString("N"), user!.Id, TokenService.Sha256Hex(token), csrf,
                nowIso, CloudTime.ToIso(now.AddDays(30)), ip, ctx.Request.Headers.UserAgent.FirstOrDefault());
            s.Users.UpdateLastLogin(user.Id, nowIso);
            RequestAuth.AppendCookie(ctx, RequestAuth.SessionCookie, token, now.AddDays(30), TimeSpan.FromDays(30));
            return Results.Json(new { username = user.Username, role = user.Role, instanceName = s.Options.InstanceName, csrf });
        });

        app.MapPost("/api/auth/logout", (HttpContext ctx, CloudServices s) =>
        {
            var session = RequestAuth.AuthenticateCookie(s, ctx);
            if (session != null) s.Sessions.Delete(session.SessionId);
            RequestAuth.DeleteCookie(ctx, RequestAuth.SessionCookie);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/me", (HttpContext ctx, CloudServices s) =>
        {
            var session = RequestAuth.AuthenticateCookie(s, ctx);
            if (session == null) return Errors.Unauthorized();
            return Results.Json(new
            {
                username = session.Username,
                role = session.Role,
                instanceName = s.Options.InstanceName,
                csrf = session.CsrfToken
            });
        });
    }
}
