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
