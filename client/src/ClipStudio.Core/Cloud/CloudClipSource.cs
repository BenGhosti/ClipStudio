namespace ClipStudio.Core;

/// <summary>Helpers for FFmpeg inputs that are HTTP URLs (cloud streaming with a device token header).</summary>
public static class CloudMediaInput
{
    public static bool IsHttpUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    public static string? HeadersForToken(string? token) =>
        string.IsNullOrEmpty(token) ? null : "Authorization: Bearer " + token + "\r\n";
}

/// <summary>Resolved media source for playback, hover preview and export (local file, cache file or authenticated cloud URL).</summary>
public sealed record ClipMediaSource(string Input, string? Headers, bool IsRemote, string? Error)
{
    public bool IsAvailable => string.IsNullOrEmpty(Error) && !string.IsNullOrWhiteSpace(Input);
}

/// <summary>Resolves the best available source of a clip: local file → playback cache → cloud stream URL.</summary>
public static class ClipSourceResolver
{
    public static ClipMediaSource Resolve(AppSettings settings, LibraryClip clip, string? currentBaseUrl = null)
    {
        // Local replica (or local + cloud) – prefer the local file.
        if (!clip.IsCloudOnly && !string.IsNullOrEmpty(clip.FilePath) && File.Exists(clip.FilePath))
            return new ClipMediaSource(clip.FilePath, null, false, null);

        string cached = CloudPaths.PlaybackCacheFile(AppPaths.DataDir, clip.Id);
        try
        {
            if (File.Exists(cached) && new FileInfo(cached).Length > 1000)
                return new ClipMediaSource(cached, null, false, null);
        }
        catch { /* ignore */ }

        if (!clip.IsCloud || !settings.Cloud.Enabled)
            return new ClipMediaSource(string.Empty, null, false, clip.CloudTombstone ? "Removed from cloud and not available on this PC." : "Clip file is not available on this PC.");

        string token = CloudToken.Unprotect(settings.Cloud.DeviceToken);
        if (string.IsNullOrEmpty(token)) return new ClipMediaSource(string.Empty, null, false, "No cloud device token configured.");

        string baseUrl = (currentBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (baseUrl.Length == 0)
        {
            baseUrl = (settings.Cloud.PublicUrl ?? string.Empty).Trim().TrimEnd('/');
            if (baseUrl.Length == 0) baseUrl = (settings.Cloud.LanUrl ?? string.Empty).Trim().TrimEnd('/');
        }
        if (baseUrl.Length == 0) return new ClipMediaSource(string.Empty, null, false, "Cloud URL is not configured.");

        string url = baseUrl + "/api/v1/clips/" + Uri.EscapeDataString(clip.Id) + "/stream";
        return new ClipMediaSource(url, CloudMediaInput.HeadersForToken(token), true, null);
    }
}

/// <summary>Playback cache helpers for cloud-only clips (cache\cloud\playback).</summary>
public static class CloudPlaybackCache
{
    public static (long Bytes, int Files) GetStats(string dataDir)
    {
        try
        {
            string dir = CloudPaths.PlaybackCacheDir(dataDir);
            if (!Directory.Exists(dir)) return (0, 0);
            long bytes = 0; int files = 0;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { bytes += new FileInfo(f).Length; files++; } catch { /* ignore */ }
            }
            return (bytes, files);
        }
        catch { return (0, 0); }
    }

    public static long Clear(string dataDir)
    {
        long freed = 0;
        try
        {
            string dir = CloudPaths.PlaybackCacheDir(dataDir);
            if (!Directory.Exists(dir)) return 0;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { long len = new FileInfo(f).Length; File.Delete(f); freed += len; } catch { /* in use */ }
            }
        }
        catch { /* ignore */ }
        return freed;
    }
}
