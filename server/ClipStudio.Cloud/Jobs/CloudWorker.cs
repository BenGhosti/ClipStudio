using System.Text.Json;
using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Storage;

namespace ClipStudio.Cloud.Jobs;

/// <summary>Background worker processing thumbnail/proxy/retag jobs and periodic cleanup tasks.</summary>
public sealed class CloudWorker : BackgroundService
{
    private readonly CloudServices _s;
    private readonly ILogger<CloudWorker> _log;

    public CloudWorker(CloudServices services, ILogger<CloudWorker> log)
    {
        _s = services;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _s.Jobs.ResetRunningToQueued();
            await CleanupAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception ex) { _log.LogWarning(ex, "Initial cleanup failed."); }

        var lastCleanup = DateTime.UtcNow;
        _log.LogInformation("Cloud worker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            JobRecord? job = null;
            try
            {
                job = _s.Jobs.Dequeue(CloudTime.NowIso());
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not dequeue job.");
            }

            if (job == null)
            {
                if ((DateTime.UtcNow - lastCleanup).TotalMinutes >= 30)
                {
                    lastCleanup = DateTime.UtcNow;
                    try { await CleanupAsync(stoppingToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (Exception ex) { _log.LogWarning(ex, "Periodic cleanup failed."); }
                }
                await _s.Queue.WaitForWorkAsync(TimeSpan.FromMilliseconds(500), stoppingToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                switch (job.Kind)
                {
                    case "thumbnail":
                        if (string.IsNullOrEmpty(job.ClipId) || !await _s.Thumbs.BuildAsync(job.ClipId, stoppingToken).ConfigureAwait(false))
                            throw new InvalidOperationException("thumbnail could not be generated");
                        break;
                    case "proxy":
                        if (!string.IsNullOrEmpty(job.ClipId)) await RunProxyAsync(job, stoppingToken).ConfigureAwait(false);
                        break;
                    case "retag":
                        if (!string.IsNullOrEmpty(job.ClipId) && !await _s.Retagger.RetagAsync(job.ClipId, stoppingToken).ConfigureAwait(false))
                            throw new InvalidOperationException("retag failed");
                        break;
                    default:
                        _log.LogWarning("Unknown job kind {Kind}", job.Kind);
                        break;
                }
                _s.Jobs.Complete(job.Id, CloudTime.NowIso());
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _s.Jobs.Requeue(job.Id);
                break;
            }
            catch (Exception ex)
            {
                _log.LogWarning("Job {Id} ({Kind}) attempt {Attempt} failed: {Error}", job.Id, job.Kind, job.Attempts, ex.Message);
                _s.Jobs.Fail(job.Id, job.Attempts, ex.Message, CloudTime.NowIso());
            }
        }
        _log.LogInformation("Cloud worker stopped.");
    }

    private async Task RunProxyAsync(JobRecord job, CancellationToken ct)
    {
        int vt = 0, at = -1, version = 1;
        try
        {
            using var doc = JsonDocument.Parse(job.Payload ?? "{}");
            var root = doc.RootElement;
            if (root.TryGetProperty("vt", out var v) && v.TryGetInt32(out int vv)) vt = vv;
            if (root.TryGetProperty("at", out var a) && a.TryGetInt32(out int aa)) at = aa;
            if (root.TryGetProperty("version", out var ver) && ver.TryGetInt32(out int vv2)) version = vv2;
        }
        catch (JsonException)
        {
            _log.LogWarning("Proxy job {Id} has an invalid payload.", job.Id);
            return;
        }
        await _s.Proxies.BuildAsync(job.ClipId!, vt, at, version, ct).ConfigureAwait(false);
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        var nowIso = CloudTime.NowIso();
        var now = DateTimeOffset.UtcNow;

        // 1. Trash: purge tombstones older than TRASH_DAYS (also remove orphan trash folders).
        var page = _s.Clips.List(null, null);
        var keepTrash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in page.Deleted)
        {
            if (c.IsPurged) continue;
            var deletedAt = CloudTime.Parse(c.DeletedAt) ?? now;
            if (deletedAt < now.AddDays(-Math.Max(1, _s.Options.TrashDays)))
            {
                ClipStore.TryDeleteDir(_s.Store.TrashDir(c.Id));
                _s.Clips.MarkPurged(c.Id, nowIso);
            }
            else
            {
                keepTrash.Add(c.Id);
            }
        }
        try
        {
            if (Directory.Exists(_s.Store.TrashRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(_s.Store.TrashRoot))
                {
                    string name = Path.GetFileName(dir);
                    if (keepTrash.Contains(name)) continue;
                    if (Directory.GetLastWriteTimeUtc(dir) < now.UtcDateTime.AddDays(-Math.Max(1, _s.Options.TrashDays)))
                        ClipStore.TryDeleteDir(dir);
                }
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "Trash cleanup skipped."); }

        // 2. Stale temporary files (older than 24h).
        try
        {
            foreach (var file in Directory.EnumerateFiles(_s.Store.TmpDir))
            {
                if (File.GetLastWriteTimeUtc(file) < now.UtcDateTime.AddHours(-24)) ClipStore.TryDeleteFile(file);
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "Tmp cleanup skipped."); }

        // 3. Proxy cache: idle rows, missing files, LRU cap.
        try
        {
            var proxies = _s.Clips.ListAllProxies();
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            var ready = new List<(ProxyRecord Row, string Path, long Size, DateTimeOffset Last)>();
            foreach (var p in proxies)
            {
                if (p.State != "ready" || string.IsNullOrEmpty(p.FileName)) continue;
                string path = Path.Combine(_s.Store.ProxiesDir, p.FileName);
                if (!File.Exists(path))
                {
                    _s.Clips.DeleteProxy(p.ClipId, p.VideoTrack, p.AudioTrack);
                    continue;
                }
                var last = CloudTime.Parse(p.LastAccessAt) ?? CloudTime.Parse(p.CreatedAt) ?? now;
                if (last < now.AddDays(-Math.Max(1, _s.Options.ProxyIdleDays)))
                {
                    ClipStore.TryDeleteFile(path);
                    _s.Clips.DeleteProxy(p.ClipId, p.VideoTrack, p.AudioTrack);
                    continue;
                }
                long size = new FileInfo(path).Length;
                referenced.Add(p.FileName);
                ready.Add((p, path, size, last));
                total += size;
            }
            long limit = (long)Math.Max(1, _s.Options.ProxyCacheGb) * 1024L * 1024L * 1024L;
            foreach (var item in ready.OrderBy(i => i.Last))
            {
                if (total <= limit) break;
                ClipStore.TryDeleteFile(item.Path);
                _s.Clips.DeleteProxy(item.Row.ClipId, item.Row.VideoTrack, item.Row.AudioTrack);
                referenced.Remove(Path.GetFileName(item.Path));
                total -= item.Size;
            }
            // Orphan proxy files (not referenced and older than 1h; temp files of running jobs are newer or end with .tmp.mp4).
            foreach (var file in Directory.EnumerateFiles(_s.Store.ProxiesDir))
            {
                string name = Path.GetFileName(file);
                if (referenced.Contains(name)) continue;
                if (name.EndsWith(".tmp.mp4", StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(file) > now.UtcDateTime.AddHours(-2)) continue;
                if (File.GetLastWriteTimeUtc(file) < now.UtcDateTime.AddHours(-1)) ClipStore.TryDeleteFile(file);
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "Proxy cache cleanup skipped."); }

        // 4. Sessions, share links, old jobs, rate-limiter memory.
        _s.LoginLimiter.Prune();
        _s.PinLimiter.Prune();
        _s.Sessions.DeleteExpired(nowIso);
        _s.Shares.DeleteExpiredShareSessions(nowIso);
        _s.Shares.DeleteOldShares(CloudTime.ToIso(now.AddDays(-30)));
        _s.Jobs.DeleteOldFinished(CloudTime.ToIso(now.AddDays(-7)));

        // 5. Re-queue pending retags (e.g. after earlier failures or a restart).
        foreach (var id in _s.Jobs.ListPendingRetagClips())
        {
            bool exists = _s.Clips.Get(id) is { IsDeleted: false };
            if (exists) _s.Queue.EnqueueIfAbsent("retag", id);
        }

        await Task.CompletedTask;
    }
}
