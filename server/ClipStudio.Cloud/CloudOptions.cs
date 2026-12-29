using System.Net;
using System.Net.Sockets;

namespace ClipStudio.Cloud;

/// <summary>
/// Deployment configuration, bound from the "ClipStudio" section. Environment variables use the
/// <c>CLIPSTUDIO__*</c> prefix (e.g. <c>CLIPSTUDIO__BASEURL</c>, <c>CLIPSTUDIO__ADMIN_PASSWORD</c>).
/// Everything deployment-specific (real domains, passwords) comes from the environment only.
/// </summary>
public sealed class CloudOptions
{
    public string BaseUrl { get; set; } = "http://localhost:8080";
    public string InstanceName { get; set; } = "ClipStudio Cloud";
    public string BrandColor { get; set; } = "#2dd4bf";
    public string AdminUser { get; set; } = "admin";
    public string? AdminPassword { get; set; }
    public string DataClips { get; set; } = "/data/clips";
    public string DataApp { get; set; } = "/data/app";
    public int MaxUploadMb { get; set; } = 8192;
    public int TrashDays { get; set; } = 14;
    public int ProxyCacheGb { get; set; } = 20;
    public int ProxyIdleDays { get; set; } = 30;
    /// <summary>auto | nvenc | cpu</summary>
    public string Transcode { get; set; } = "auto";
    public int ProxyMaxHeight { get; set; } = 1080;
    public string Ffmpeg { get; set; } = "/usr/bin/ffmpeg";
    public string Ffprobe { get; set; } = "/usr/bin/ffprobe";

    /// <summary>
    /// Optional comma-separated IPs/CIDRs of reverse proxies whose forwarding headers (CF-Connecting-IP, X-Real-IP,
    /// X-Forwarded-For, X-Forwarded-Proto, CF-Visitor) are trusted. Empty = trust only loopback/private peers
    /// (normal Docker bridge gateway and LAN reverse proxies). Never trust forwarding headers from public peers.
    /// </summary>
    public string? TrustedProxies { get; set; }

    /// <summary>Always mark cookies Secure (HTTPS-only deployments where the proxy does not forward X-Forwarded-Proto).</summary>
    public bool ForceSecureCookies { get; set; }

    /// <summary>Optional base64-encoded 32-byte key for encrypting share tokens (kept out of the SQLite DB).</summary>
    public string? ShareKey { get; set; }

    /// <summary>
    /// Explicit environment overrides for the documented names (CLIPSTUDIO__DATA_CLIPS, CLIPSTUDIO__INSTANCE_NAME, ...).
    /// The .NET configuration binder does not map underscores to camel-case property names, so these are read directly.
    /// </summary>
    public void ApplyEnvironment()
    {
        Env("BASEURL", v => BaseUrl = v);
        Env("INSTANCE_NAME", v => InstanceName = v);
        Env("BRAND_COLOR", v => BrandColor = v);
        Env("ADMIN_USER", v => AdminUser = v);
        string? password = Environment.GetEnvironmentVariable("CLIPSTUDIO__ADMIN_PASSWORD");
        if (!string.IsNullOrEmpty(password)) AdminPassword = password;
        Env("DATA_CLIPS", v => DataClips = v);
        Env("DATA_APP", v => DataApp = v);
        EnvInt("MAX_UPLOAD_MB", v => MaxUploadMb = v);
        EnvInt("TRASH_DAYS", v => TrashDays = v);
        EnvInt("PROXY_CACHE_GB", v => ProxyCacheGb = v);
        EnvInt("PROXY_IDLE_DAYS", v => ProxyIdleDays = v);
        EnvInt("PROXY_MAX_HEIGHT", v => ProxyMaxHeight = v);
        Env("TRANSCODE", v => Transcode = v);
        Env("FFMPEG", v => Ffmpeg = v);
        Env("FFPROBE", v => Ffprobe = v);
        Env("TRUSTED_PROXIES", v => TrustedProxies = v);
        EnvBool("FORCE_SECURE_COOKIES", v => ForceSecureCookies = v);
        Env("SHARE_KEY", v => ShareKey = v);
    }

    private static void EnvBool(string name, Action<bool> set)
    {
        string? value = Environment.GetEnvironmentVariable("CLIPSTUDIO__" + name);
        if (string.IsNullOrWhiteSpace(value)) return;
        string v = value.Trim().ToLowerInvariant();
        if (v is "1" or "true" or "yes" or "on") set(true);
        else if (v is "0" or "false" or "no" or "off") set(false);
    }

    /// <summary>True when forwarding headers from this direct peer may be trusted.</summary>
    public bool IsTrustedProxy(IPAddress? address)
    {
        if (address == null) return false;
        IPAddress peer = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        string? configured = (TrustedProxies ?? string.Empty).Trim();
        if (configured.Length > 0)
        {
            foreach (string raw in configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryParseNetwork(raw, out var network, out int prefix) && NetworkContains(network, prefix, peer)) return true;
            }
            return false;
        }
        return peer.AddressFamily == AddressFamily.InterNetworkV6
            ? IPAddress.IsLoopback(peer) || peer.IsIPv6LinkLocal || peer.IsIPv6SiteLocal || IsUniqueLocal(peer)
            : IsPrivateIPv4(peer.GetAddressBytes());
    }

    private static bool IsPrivateIPv4(byte[] b) =>
        b[0] == 10 ||
        (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
        (b[0] == 192 && b[1] == 168) ||
        (b[0] == 127) ||
        (b[0] == 169 && b[1] == 254) ||
        (b[0] == 100 && b[1] >= 64 && b[1] <= 127);

    private static bool IsUniqueLocal(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        return b.Length == 16 && (b[0] & 0xFE) == 0xFC;
    }

    private static bool TryParseNetwork(string raw, out IPAddress network, out int prefix)
    {
        network = IPAddress.None;
        prefix = 0;
        string text = raw.Trim();
        int slash = text.IndexOf('/');
        if (slash >= 0)
        {
            if (!int.TryParse(text[(slash + 1)..], out prefix)) return false;
            text = text[..slash];
        }
        if (!IPAddress.TryParse(text, out var parsed)) return false;
        if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
        int max = parsed.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (slash < 0) prefix = max;
        if (prefix < 0 || prefix > max) return false;
        network = parsed;
        return true;
    }

    private static bool NetworkContains(IPAddress network, int prefix, IPAddress peer)
    {
        if (network.AddressFamily != peer.AddressFamily) return false;
        byte[] a = network.GetAddressBytes();
        byte[] b = peer.GetAddressBytes();
        int fullBytes = prefix / 8;
        for (int i = 0; i < fullBytes; i++)
            if (a[i] != b[i]) return false;
        int remainingBits = prefix % 8;
        if (remainingBits == 0) return true;
        int mask = 0xFF << (8 - remainingBits) & 0xFF;
        return (a[fullBytes] & mask) == (b[fullBytes] & mask);
    }

    private static void Env(string name, Action<string> set)
    {
        string? value = Environment.GetEnvironmentVariable("CLIPSTUDIO__" + name);
        if (!string.IsNullOrWhiteSpace(value)) set(value.Trim());
    }

    private static void EnvInt(string name, Action<int> set)
    {
        string? value = Environment.GetEnvironmentVariable("CLIPSTUDIO__" + name);
        if (!string.IsNullOrWhiteSpace(value) && int.TryParse(value.Trim(), out int n)) set(n);
    }
}
