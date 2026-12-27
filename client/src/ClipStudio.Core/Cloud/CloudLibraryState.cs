using System.Text.Json;

namespace ClipStudio.Core;

/// <summary>
/// Cached cloud index (all devices' clips + tombstones). Refreshed from the server; persisted to
/// cache\cloud\clips-index.json so the merged view also works offline. Pure merge logic is unit-testable.
/// </summary>
public sealed class CloudLibraryState
{
    private sealed class CacheFile
    {
        public DateTimeOffset? FetchedAtUtc { get; set; }
        public string? BaseUrl { get; set; }
        public List<CloudClipDto> Clips { get; set; } = [];
        public List<string> Tombstones { get; set; } = [];
        public string? ETag { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true, WriteIndented = false };
    private readonly object _gate = new();
    private readonly string _cachePath;
    private string? _etag;

    public bool Online { get; private set; }
    public string? LastError { get; private set; }
    public string? InstanceName { get; private set; }
    public DateTimeOffset? FetchedAtUtc { get; private set; }
    public string? BaseUrl { get; private set; }
    public List<CloudClipDto> Clips { get; private set; } = [];
    public HashSet<string> Tombstones { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public CloudLibraryState(string dataDir) => _cachePath = CloudPaths.IndexCacheFile(dataDir);

    public void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            var file = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(_cachePath), JsonOpts);
            if (file == null) return;
            lock (_gate)
            {
                Clips = file.Clips ?? [];
                Tombstones = new HashSet<string>(file.Tombstones ?? [], StringComparer.OrdinalIgnoreCase);
                FetchedAtUtc = file.FetchedAtUtc;
                BaseUrl = file.BaseUrl;
                _etag = file.ETag;
                Online = false;
                LastError = null;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Cloud index cache could not be read", ex);
        }
    }

    public void SaveCache()
    {
        try
        {
            CacheFile file;
            lock (_gate)
            {
                file = new CacheFile { FetchedAtUtc = FetchedAtUtc, BaseUrl = BaseUrl, Clips = Clips.ToList(), Tombstones = Tombstones.ToList(), ETag = _etag };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            string tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, JsonOpts));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Cloud index cache could not be saved", ex);
        }
    }

    /// <summary>Fetches the full cloud library. Returns false and marks the state offline on failure.</summary>
    public async Task<bool> RefreshAsync(CloudClient client, CancellationToken ct = default)
    {
        try
        {
            string? etag;
            lock (_gate) etag = _etag;
            var res = await client.ListAsync(ct, etag).ConfigureAwait(false);
            if (res.NotModified)
            {
                // 304: cloud library is unchanged - do not rewrite clips-index.json on every poll.
                lock (_gate)
                {
                    FetchedAtUtc = DateTimeOffset.UtcNow;
                    BaseUrl = client.CurrentBaseUrl;
                    Online = true;
                    LastError = null;
                    if (!string.IsNullOrWhiteSpace(res.ETag)) _etag = res.ETag;
                }
                return true;
            }
            lock (_gate)
            {
                Clips = res.Clips ?? [];
                Tombstones = new HashSet<string>((res.Deleted ?? []).Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
                FetchedAtUtc = DateTimeOffset.UtcNow;
                BaseUrl = client.CurrentBaseUrl;
                _etag = res.ETag;
                Online = true;
                LastError = null;
            }
            SaveCache();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                Online = false;
                LastError = ex.Message;
            }
            return false;
        }
    }

    public void MarkOffline(string? error)
    {
        lock (_gate)
        {
            Online = false;
            LastError = error;
        }
    }

    public CloudClipDto? FindCloudClip(string id)
    {
        lock (_gate) return Clips.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public Dictionary<string, CloudClipDto> CloudById()
    {
        lock (_gate) return Clips.ToDictionary(c => c.Id, c => c, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Merges local clips with the cloud index: local clips get presence flags (cloud / tombstone / pending upload),
    /// cloud clips without a local copy become cloud-only entries.
    /// </summary>
    public List<LibraryClip> Merge(IReadOnlyList<LibraryClip> localClips, Func<string, (bool Pending, string? State, string? Error)>? pendingLookup = null, Func<string, bool>? pendingPatchLookup = null)
    {
        Dictionary<string, CloudClipDto> byId;
        HashSet<string> tombstones;
        lock (_gate)
        {
            byId = Clips.ToDictionary(c => c.Id, c => c, StringComparer.OrdinalIgnoreCase);
            tombstones = new HashSet<string>(Tombstones, StringComparer.OrdinalIgnoreCase);
        }
        var result = new List<LibraryClip>(localClips.Count + byId.Count);
        var localIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var local in localClips)
        {
            localIds.Add(local.Id);
            local.IsCloudOnly = false;
            local.CloudTombstone = false;
            local.PendingUpload = false;
            local.PendingState = null;
            local.CloudError = null;
            local.CloudUpdatedAt = null;
            local.CloudSha256 = null;
            if (byId.TryGetValue(local.Id, out var cloud))
            {
                local.IsCloud = true;
                local.CloudUpdatedAt = cloud.UpdatedAt;
                local.CloudSha256 = cloud.Sha256;
                local.DeviceName = cloud.DeviceName;
            }
            else
            {
                local.IsCloud = false;
                local.DeviceName ??= Environment.MachineName;
                if (tombstones.Contains(local.Id)) local.CloudTombstone = true;
            }
            if (pendingLookup != null)
            {
                var pending = pendingLookup(local.Id);
                if (pending.Pending)
                {
                    local.PendingUpload = true;
                    local.PendingState = pending.State;
                    local.CloudError = pending.Error;
                }
            }
            if (pendingPatchLookup != null && pendingPatchLookup(local.Id))
                local.PendingState = local.PendingState ?? "Renaming queued";
            result.Add(local);
        }
        foreach (var cloud in byId.Values)
        {
            if (localIds.Contains(cloud.Id)) continue;
            var c = cloud.ToLibraryClip();
            c.DeviceName = cloud.DeviceName ?? c.DeviceName;
            c.CloudSha256 = cloud.Sha256;
            c.CloudUpdatedAt = cloud.UpdatedAt;
            result.Add(c);
        }
        return result;
    }

    /// <summary>Short presence text for tooltips / viewer header.</summary>
    public static string DescribePresence(LibraryClip clip)
    {
        if (clip.IsCloudOnly) return "Cloud only";
        if (clip.PendingUpload) return string.IsNullOrEmpty(clip.PendingState) ? "Uploading…" : clip.PendingState!;
        if (clip.CloudTombstone) return "Removed from cloud";
        if (clip.IsCloud) return "This PC + Cloud";
        return "Only on this PC";
    }
}

/// <summary>Cache for cloud thumbnails (cache\thumbs\cloud_<id>_<updated>.jpg).</summary>
public static class CloudThumbs
{
    public static string CachePath(string dataDir, string clipId, string? updatedAt)
    {
        string safeId = CloudPaths.SanitizeId(clipId);
        string ver = new((updatedAt ?? "0").Where(char.IsLetterOrDigit).ToArray());
        if (ver.Length > 24) ver = ver[^24..];
        if (ver.Length == 0) ver = "0";
        return Path.Combine(ThumbnailService.ThumbsDir(dataDir), $"cloud_{safeId}_{ver}.jpg");
    }

    public static string? FindCached(string dataDir, string clipId, string? updatedAt)
    {
        try
        {
            string path = CachePath(dataDir, clipId, updatedAt);
            return File.Exists(path) && new FileInfo(path).Length > 500 ? path : null;
        }
        catch { return null; }
    }

    public static async Task<string?> EnsureAsync(CloudClient client, LibraryClip clip, string dataDir, CancellationToken ct = default)
    {
        string path = CachePath(dataDir, clip.Id, clip.CloudUpdatedAt);
        string? cached = FindCached(dataDir, clip.Id, clip.CloudUpdatedAt);
        if (cached != null) return cached;
        try
        {
            byte[]? bytes = await client.DownloadThumbAsync(clip.Id, ct).ConfigureAwait(false);
            if (bytes == null || bytes.Length < 100) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp.jpg";
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
            string prefix = $"cloud_{CloudPaths.SanitizeId(clip.Id)}_";
            foreach (var f in Directory.EnumerateFiles(ThumbnailService.ThumbsDir(dataDir), prefix + "*.jpg"))
            {
                if (!string.Equals(Path.GetFileName(f), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(f); } catch { /* ignore */ }
                }
            }
            return path;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Warn("Cloud thumbnail could not be cached for " + clip.Id, ex);
            return null;
        }
    }
}
