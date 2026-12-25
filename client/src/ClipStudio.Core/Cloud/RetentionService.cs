namespace ClipStudio.Core;

public sealed class RetentionResult
{
    public int EvictedCount { get; set; }
    public long BytesFreed { get; set; }
    public List<string> EvictedTitles { get; } = [];
    public override string ToString() => EvictedCount == 0 ? "Nothing to free up." : $"{EvictedCount} clip(s) removed from this PC ({UiBytes(BytesFreed)} freed).";

    private static string UiBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = Math.Max(0, bytes);
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return (i == 0 ? v.ToString("0") : v.ToString("0.0")) + " " + units[i];
    }
}

/// <summary>
/// Local retention policy. Hard safety rules: never evict a clip that is not confirmed in the cloud with the same
/// SHA-256 (and unchanged local bytes), never evict pinned clips, never evict clips with pending uploads/renames.
/// The selection function is pure so it can be unit-tested without network access.
/// </summary>
public static class RetentionService
{
    public static bool IsVerifiedInCloud(LibraryClip local, LibraryClip? cloud)
    {
        if (cloud == null) return false;
        if (!local.IsLocal || local.IsCloudOnly) return false;
        if (string.IsNullOrEmpty(local.Sha256) || string.IsNullOrEmpty(cloud.CloudSha256)) return false;
        if (!string.Equals(local.Sha256, cloud.CloudSha256, StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(local.Title ?? string.Empty, cloud.Title ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Returns the local clips that the policy would evict (oldest first).</summary>
    public static List<LibraryClip> SelectEvictions(
        IReadOnlyList<LibraryClip> localClips,
        IReadOnlyDictionary<string, LibraryClip> cloudById,
        CloudSettings settings,
        Func<string, bool> hasPendingWork,
        DateTimeOffset nowUtc,
        Func<LibraryClip, string?> verifyLocalSha,
        bool freeUpAll = false)
    {
        bool Eligible(LibraryClip c)
        {
            if (!c.IsLocal || c.IsCloudOnly || c.Pinned) return false;
            if (!cloudById.TryGetValue(c.Id, out var cloud)) return false;
            if (hasPendingWork(c.Id)) return false;
            if (!IsVerifiedInCloud(c, cloud)) return false;
            string? sha = verifyLocalSha(c);
            return sha != null && string.Equals(sha, c.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        string mode = (settings.RetentionMode ?? "keepAll").ToLowerInvariant();
        if (freeUpAll || mode == "cloudonly")
            return localClips.Where(Eligible).OrderBy(c => c.RecordedAtUtc).ToList();
        if (mode == "keepall") return [];
        if (mode == "days")
        {
            var cutoff = nowUtc.AddDays(-Math.Max(1, settings.RetentionDays));
            return localClips.Where(c => c.RecordedAtUtc < cutoff && Eligible(c)).OrderBy(c => c.RecordedAtUtc).ToList();
        }
        if (mode == "maxgb")
        {
            long limit = (long)Math.Max(1, settings.RetentionMaxGb) * 1024L * 1024L * 1024L;
            long total = localClips.Where(c => c.IsLocal && !c.IsCloudOnly).Sum(c => c.SizeBytes);
            var evict = new List<LibraryClip>();
            foreach (var c in localClips.Where(c => c.IsLocal && !c.IsCloudOnly).OrderBy(c => c.RecordedAtUtc))
            {
                if (total <= limit) break;
                if (!Eligible(c)) continue;
                evict.Add(c);
                total -= c.SizeBytes;
            }
            return evict;
        }
        return [];
    }

    /// <summary>Applies the configured policy (or frees up all verified, non-pinned clips) against the live library.</summary>
    public static Task<RetentionResult> ApplyAsync(AppSettings settings, LibraryService library, CloudLibraryState state, CloudUploadQueue queue, bool freeUpAll, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var result = new RetentionResult();
            if (!settings.Cloud.Enabled || !state.Online) return result;
            var cloudById = state.CloudById().ToDictionary(kv => kv.Key, kv => kv.Value.ToLibraryClip(), StringComparer.OrdinalIgnoreCase);
            var locals = library.GetAll();
            var evictions = SelectEvictions(locals, cloudById, settings.Cloud,
                id => queue.HasPendingUpload(id) || queue.HasPendingPatch(id),
                DateTimeOffset.UtcNow,
                clip => CloudHash.TrySha256File(clip.FilePath),
                freeUpAll);
            foreach (var clip in evictions)
            {
                ct.ThrowIfCancellationRequested();
                if (library.DeleteLocalClip(clip.Id))
                {
                    result.EvictedCount++;
                    result.BytesFreed += clip.SizeBytes;
                    result.EvictedTitles.Add(ClipTitles.DisplayTitle(clip));
                    Log.Info("Retention evicted local clip: " + clip.Id);
                }
            }
            return result;
        }, ct);
    }
}
