using System.Security.Cryptography;
using System.Text;
using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Endpoints;

namespace ClipStudio.Cloud.Auth;

public sealed record AuthResult(SessionUser? Session, DeviceRecord? Device, IResult? Error)
{
    public bool Ok => Error == null;
}

/// <summary>Cookie sessions, bearer device tokens and CSRF validation helpers.</summary>
public static class RequestAuth
{
    public const string SessionCookie = "cs_session";
    public const string ShareCookie = "cs_share";
    public const string CsrfHeader = "X-CSRF";

    public static string ClientIp(HttpContext ctx)
    {
        // Behind Cloudflare + reverse proxy: CF-Connecting-IP is overwritten by Cloudflare at the edge and is the
        // real client address (the X-Forwarded-For chain would only contain the Cloudflare edge IP).
        string? cf = ctx.Request.Headers["CF-Connecting-IP"].FirstOrDefault();
        if (TryNormalizeIp(cf, out string ip)) return ip;

        string? real = ctx.Request.Headers["X-Real-IP"].FirstOrDefault();
        if (TryNormalizeIp(real, out ip)) return ip;

        // Standard reverse proxies (Nginx/NPM/SWAG) append the real peer at the END of X-Forwarded-For. Never trust
        // the first entry: clients can prepend arbitrary values to the header.
        string? xff = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(xff))
        {
            foreach (string part in xff.Split(',').Reverse())
            {
                if (TryNormalizeIp(part, out ip)) return ip;
            }
        }
        string remote = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return TryNormalizeIp(remote, out ip) ? ip : remote;
    }

    private static bool TryNormalizeIp(string? raw, out string ip)
    {
        ip = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith('"') && s.EndsWith('"') && s.Length >= 2) s = s[1..^1].Trim();
        if (s.StartsWith('[') && s.Contains(']')) s = s[1..s.IndexOf(']')];
        else if (s.Count(ch => ch == ':') == 1) s = s[..s.IndexOf(':')]; // IPv4:port
        if (!System.Net.IPAddress.TryParse(s, out var addr)) return false;
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        ip = addr.ToString();
        return true;
    }

    public static bool IsHttps(HttpContext ctx) =>
        ctx.Request.IsHttps || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault(), "https", StringComparison.OrdinalIgnoreCase);

    public static void AppendCookie(HttpContext ctx, string name, string value, DateTimeOffset? expires, TimeSpan? maxAge = null)
    {
        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure = IsHttps(ctx),
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true
        };
        if (expires.HasValue) options.Expires = expires.Value;
        if (maxAge.HasValue) options.MaxAge = maxAge.Value;
        ctx.Response.Cookies.Append(name, value, options);
    }

    public static void DeleteCookie(HttpContext ctx, string name)
    {
        ctx.Response.Cookies.Delete(name, new CookieOptions
        {
            HttpOnly = true,
            Secure = IsHttps(ctx),
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });
    }

    public static SessionUser? AuthenticateCookie(CloudServices s, HttpContext ctx)
    {
        if (!ctx.Request.Cookies.TryGetValue(SessionCookie, out string? token) || string.IsNullOrWhiteSpace(token)) return null;
        return s.Sessions.GetByTokenHash(TokenService.Sha256Hex(token), CloudTime.NowIso());
    }

    public static DeviceRecord? AuthenticateDevice(CloudServices s, HttpContext ctx)
    {
        string? header = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        string token = header["Bearer ".Length..].Trim();
        if (!token.StartsWith("csd_", StringComparison.Ordinal)) return null;
        var device = s.Devices.GetByTokenHash(TokenService.Sha256Hex(token));
        if (device == null || !string.IsNullOrEmpty(device.RevokedAt)) return null;
        s.Devices.Touch(device.Id, CloudTime.NowIso(), ClientIp(ctx));
        return device;
    }

    public static bool CsrfValid(HttpContext ctx, SessionUser session)
    {
        string? header = ctx.Request.Headers[CsrfHeader].FirstOrDefault();
        if (string.IsNullOrEmpty(header) || string.IsNullOrEmpty(session.CsrfToken)) return false;
        byte[] a = Encoding.UTF8.GetBytes(header);
        byte[] b = Encoding.UTF8.GetBytes(session.CsrfToken);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static AuthResult RequireDeviceOrCookie(CloudServices s, HttpContext ctx, bool csrfForCookie)
    {
        bool hasBearer = ctx.Request.Headers.Authorization.Any(h => !string.IsNullOrEmpty(h) && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase));
        if (hasBearer)
        {
            var device = AuthenticateDevice(s, ctx);
            return device != null
                ? new AuthResult(null, device, null)
                : new AuthResult(null, null, Errors.Unauthorized("Invalid or revoked device token."));
        }
        var session = AuthenticateCookie(s, ctx);
        if (session == null) return new AuthResult(null, null, Errors.Unauthorized());
        if (csrfForCookie && !CsrfValid(ctx, session)) return new AuthResult(session, null, Errors.Csrf());
        return new AuthResult(session, null, null);
    }

    public static (SessionUser? Session, IResult? Error) RequireCookie(CloudServices s, HttpContext ctx, bool csrf)
    {
        var session = AuthenticateCookie(s, ctx);
        if (session == null) return (null, Errors.Unauthorized());
        if (csrf && !CsrfValid(ctx, session)) return (session, Errors.Csrf());
        return (session, null);
    }
}
