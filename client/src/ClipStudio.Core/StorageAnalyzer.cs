using System.Security.Cryptography;

namespace ClipStudio.Core;

public sealed class DuplicateGroup
{
    public string Hash { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public List<LibraryClip> Clips { get; init; } = [];
    public long WastedBytes => SizeBytes * Math.Max(0, Clips.Count - 1);
}

public sealed class StorageAnalysisResult
{
    public int ClipCount { get; init; }
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public bool DriveReady { get; init; }
    public List<LibraryClip> Largest { get; init; } = [];
    public List<DuplicateGroup> DuplicateGroups { get; init; } = [];
    public long DuplicateWastedBytes { get; init; }
    public int HashedFiles { get; init; }
}

/// <summary>
/// Finds the largest clips and real duplicate files (same size + identical SHA-256) in the local library, plus free
/// disk space – the data behind the Storage Analyzer in Settings.
/// </summary>
public static class StorageAnalyzer
{
    public static async Task<StorageAnalysisResult> AnalyzeAsync(IReadOnlyList<LibraryClip> clips, string dataDir, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var locals = new List<(LibraryClip Clip, long Size)>();
        foreach (var c in clips)
        {
            if (string.IsNullOrWhiteSpace(c.FilePath)) continue;
            try
            {
                var fi = new FileInfo(c.FilePath);
                if (!fi.Exists) continue;
                locals.Add((c, fi.Length));
            }
            catch { /* ignore unreadable clip */ }
        }
        long total = 0;
        foreach (var l in locals) total += l.Size;
        var largest = locals.OrderByDescending(l => l.Size).Take(10).Select(l => l.Clip).ToList();

        // Duplicate candidates: only files with identical byte size are hashed, which keeps the scan fast.
        var candidates = locals.Where(l => l.Size >= 1_000_000)
            .GroupBy(l => l.Size)
            .Where(g => g.Count() > 1)
            .ToList();
        int totalToHash = candidates.Sum(g => g.Count());
        int done = 0;
        var bySizeHash = new Dictionary<(long Size, string Hash), List<LibraryClip>>();
        foreach (var group in candidates)
        {
            foreach (var (clip, size) in group)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                progress?.Report($"Checking duplicates {done}/{totalToHash}: {ClipTitles.DisplayTitle(clip)}");
                try
                {
                    string hash = await ComputeSha256Async(clip.FilePath, ct).ConfigureAwait(false);
                    var key = (size, hash);
                    if (!bySizeHash.TryGetValue(key, out var list)) bySizeHash[key] = list = [];
                    list.Add(clip);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Warn("Duplicate check could not hash " + clip.FileName, ex); }
            }
        }
        var duplicateGroups = bySizeHash
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => new DuplicateGroup { Hash = kv.Key.Hash, SizeBytes = kv.Key.Size, Clips = kv.Value.OrderBy(c => c.RecordedAtLocal).ToList() })
            .OrderByDescending(g => g.WastedBytes)
            .ToList();

        long free = 0;
        bool ready = false;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(dataDir));
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                ready = drive.IsReady;
                if (ready) free = drive.AvailableFreeSpace;
            }
        }
        catch { /* ignore */ }

        return new StorageAnalysisResult
        {
            ClipCount = locals.Count,
            TotalBytes = total,
            FreeBytes = free,
            DriveReady = ready,
            Largest = largest,
            DuplicateGroups = duplicateGroups,
            DuplicateWastedBytes = duplicateGroups.Sum(g => g.WastedBytes),
            HashedFiles = done
        };
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, useAsync: true);
        byte[] hash = await sha.ComputeHashAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }
}
