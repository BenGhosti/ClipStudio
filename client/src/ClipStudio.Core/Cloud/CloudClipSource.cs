namespace ClipStudio.Core;

/// <summary>Helpers for FFmpeg inputs that are HTTP URLs (cloud streaming with a device token header).</summary>
public static class CloudMediaInput
{
    public static bool IsHttpUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    public static string? HeadersForToken(string? token) =>
        string.IsNullOrEmpty(token) ? null : "Authorization: Bearer " + token + "\r\n";

    public static bool IsHttpsUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Explicitly enforces certificate verification whenever FFmpeg reads an https:// input (system trust store).</summary>
    public static void AppendTlsVerify(List<string> args, string? input)
    {
        if (!IsHttpsUrl(input)) return;
        args.Add("-tls_verify");
        args.Add("1");
    }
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

        string? cached = CloudPlaybackCache.FindCached(AppPaths.DataDir, clip);
        if (cached != null)
        {
            CloudPlaybackCache.Touch(AppPaths.DataDir, clip);
            return new ClipMediaSource(cached, null, false, null);
        }

        if (!clip.IsCloud || !settings.Cloud.Enabled)
            return new ClipMediaSource(string.Empty, null, false, clip.CloudTombstone ? "Removed from cloud and not available on this PC." : "Clip file is not available on this PC.");

        string token = CloudToken.Unprotect(settings.Cloud.DeviceToken);
        if (string.IsNullOrEmpty(token)) return new ClipMediaSource(string.Empty, null, false, "No cloud device token configured.");

        string baseUrl = (currentBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (baseUrl.Length == 0)
        {
            string pub = (settings.Cloud.PublicUrl ?? string.Empty).Trim().TrimEnd('/');
            if (CloudSettings.IsHttpsUrl(pub)) baseUrl = pub;
            if (baseUrl.Length == 0)
            {
                string lan = (settings.Cloud.LanUrl ?? string.Empty).Trim().TrimEnd('/');
                if (CloudSettings.IsHttpUrl(lan)) baseUrl = lan;
            }
        }
        if (baseUrl.Length == 0) return new ClipMediaSource(string.Empty, null, false, "Cloud URL is not configured.");

        string url = baseUrl + "/api/v1/clips/" + Uri.EscapeDataString(clip.Id) + "/stream";
        return new ClipMediaSource(url, CloudMediaInput.HeadersForToken(token), true, null);
    }
}

/// <summary>Playback cache helpers for cloud-only clips (cache\cloud\playback, LRU by CacheMaxGb).</summary>
public static class CloudPlaybackCache
{
    public static (long Bytes, int Files) GetStats(string dataDir)
    {
        try
        {
            string dir = CloudPaths.PlaybackCacheDir(dataDir);
            if (!Directory.Exists(dir)) return (0, 0);
            long bytes = 0; int files = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*.mkv"))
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

    /// <summary>Returns the cached local file of a cloud clip when present and matching its cloud version.</summary>
    public static string? FindCached(string dataDir, LibraryClip clip)
    {
        try
        {
            string path = CloudPaths.PlaybackCacheFile(dataDir, clip.Id);
            if (!File.Exists(path) || new FileInfo(path).Length < 1000) return null;
            string sidecar = path + ".sha256";
            if (File.Exists(sidecar) && !string.IsNullOrWhiteSpace(clip.CloudSha256))
            {
                string expected = File.ReadAllText(sidecar).Trim();
                if (expected.Length > 0 && !string.Equals(expected, clip.CloudSha256, StringComparison.OrdinalIgnoreCase))
                {
                    // Cloud copy changed since the cache was written.
                    return null;
                }
            }
            return path;
        }
        catch { return null; }
    }

    public static void Touch(string dataDir, LibraryClip clip)
    {
        try
        {
            string path = CloudPaths.PlaybackCacheFile(dataDir, clip.Id);
            if (File.Exists(path)) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch { /* ignore */ }
    }

    /// <summary>
    /// Ensures the cloud-only clip is downloaded to cache\cloud\playback (SHA-256 verified against the cloud index),
    /// writes a version sidecar and enforces the CacheMaxGb LRU limit. Returns the local cache path or null.
    /// </summary>
    public static async Task<string?> EnsureAsync(CloudClient client, LibraryClip clip, string dataDir, int maxCacheGb, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string? existing = FindCached(dataDir, clip);
        if (existing != null)
        {
            Touch(dataDir, clip);
            return existing;
        }
        string path = CloudPaths.PlaybackCacheFile(dataDir, clip.Id);
        string tmp = path + ".download";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string? expectedSha = string.IsNullOrWhiteSpace(clip.CloudSha256) ? null : clip.CloudSha256!.Trim().ToLowerInvariant();
            await client.DownloadClipAsync(clip.Id, tmp, progress, ct, expectedSha, clip.SizeBytes).ConfigureAwait(false);
            string sha = expectedSha ?? await CloudHash.Sha256FileAsync(tmp, null, ct).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
            File.WriteAllText(path + ".sha256", sha);
            Touch(dataDir, clip);
            EnforceLimit(dataDir, maxCacheGb, path);
            Log.Info($"Cloud playback cache stored: {clip.Id} ({new FileInfo(path).Length / 1048576.0:0.0} MB)");
            return path;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn("Cloud clip could not be cached for " + clip.Id, ex);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            return null;
        }
    }

    public static void Remove(string dataDir, string clipId)
    {
        try
        {
            string path = CloudPaths.PlaybackCacheFile(dataDir, clipId);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".sha256")) File.Delete(path + ".sha256");
        }
        catch { /* ignore */ }
    }

    public static void EnforceLimit(string dataDir, int maxGb, string? keepPath = null)
    {
        try
        {
            string dir = CloudPaths.PlaybackCacheDir(dataDir);
            if (!Directory.Exists(dir)) return;
            long limit = (long)Math.Max(1, maxGb) * 1024L * 1024L * 1024L;
            var files = new List<(string Path, long Size, DateTime Last)>();
            long total = 0;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (f.EndsWith(".download", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var fi = new FileInfo(f);
                    files.Add((f, fi.Length, fi.LastWriteTimeUtc));
                    total += fi.Length;
                }
                catch { /* ignore */ }
            }
            foreach (var item in files.OrderBy(f => f.Last))
            {
                if (total <= limit) break;
                if (keepPath != null && string.Equals(item.Path, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    File.Delete(item.Path);
                    if (File.Exists(item.Path + ".sha256")) File.Delete(item.Path + ".sha256");
                    total -= item.Size;
                }
                catch { /* in use: try next */ }
            }
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (!f.EndsWith(".download", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f);
                }
                catch { /* ignore */ }
            }
        }
        catch (Exception ex) { Log.Warn("Playback cache cleanup failed", ex); }
    }
}
