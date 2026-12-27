using System.Text.Json;

namespace ClipStudio.Core;

public sealed class CloudUploadCompleted
{
    public string ClipId { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string Sha256 { get; init; } = string.Empty;
    public CloudClipDto CloudClip { get; init; } = new();
}

public sealed class CloudPatchCompleted
{
    public string ClipId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public CloudClipDto CloudClip { get; init; } = new();
}

public sealed class CloudQueueUploadInfo
{
    public string ClipId { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string State { get; init; } = "queued"; // queued | uploading | waiting
    public double Progress { get; init; }
    public int Attempts { get; init; }
    public string? LastError { get; init; }
    public DateTime? NextAttemptUtc { get; init; }
    public bool Failed { get; init; }
}

public sealed class CloudQueueSnapshot
{
    public List<CloudQueueUploadInfo> Uploads { get; init; } = [];
    public int PatchCount { get; init; }
    public bool Paused { get; init; }
    public string? ActiveClipId { get; init; }
    public double Progress { get; init; }
}

public sealed class CloudClipQueueStatus
{
    public bool Pending { get; init; }
    public bool Uploading { get; init; }
    public double Progress { get; init; }
    public string? State { get; init; }
    public string? Error { get; init; }
    public int Attempts { get; init; }
    public DateTime? NextAttemptUtc { get; init; }
}

/// <summary>
/// Persistent background upload queue (config\cloud-queue.json): one upload at a time, SHA-256 verified by the
/// server before completion, retries with backoff (5 s, 30 s, 2 min, 10 min …) and queued offline renames (PATCH).
/// </summary>
public sealed class CloudUploadQueue : IDisposable
{
    private sealed class QueueUpload
    {
        public string ClipId { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }
        public bool Failed { get; set; }
    }

    private sealed class QueuePatch
    {
        public string ClipId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }
        public bool Failed { get; set; }
    }

    private sealed class QueueFile
    {
        public List<QueueUpload> Uploads { get; set; } = [];
        public List<QueuePatch> Patches { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private readonly Func<AppSettings> _settings;
    private readonly CloudClient _client;
    private readonly string _queuePath;
    private readonly object _gate = new();
    private readonly List<QueueUpload> _uploads = [];
    private readonly List<QueuePatch> _patches = [];
    private readonly SemaphoreSlim _signal = new(0, 1024);
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private string? _activeClipId;
    private double _activeProgress;
    private DateTime _lastProgressRaiseUtc = DateTime.MinValue;
    private bool _paused;
    private bool _disposed;

    public event Action? Changed;
    public event Action<CloudUploadCompleted>? UploadCompleted;
    public event Action<CloudPatchCompleted>? PatchCompleted;

    public CloudUploadQueue(Func<AppSettings> settingsProvider, CloudClient client, string dataDir)
    {
        _settings = settingsProvider;
        _client = client;
        _queuePath = CloudPaths.UploadQueueFile(dataDir);
        Load();
    }

    public bool IsPaused { get { lock (_gate) return _paused; } }

    private void Load()
    {
        try
        {
            if (!File.Exists(_queuePath)) return;
            var file = JsonSerializer.Deserialize<QueueFile>(File.ReadAllText(_queuePath), JsonOpts);
            if (file == null) return;
            lock (_gate)
            {
                foreach (var u in file.Uploads ?? [])
                {
                    if (string.IsNullOrWhiteSpace(u.ClipId) || string.IsNullOrWhiteSpace(u.FilePath)) continue;
                    if (!File.Exists(u.FilePath)) continue; // drop entries whose file vanished
                    u.NextAttemptUtc = u.NextAttemptUtc?.ToUniversalTime();
                    _uploads.Add(u);
                }
                foreach (var p in file.Patches ?? [])
                {
                    if (string.IsNullOrWhiteSpace(p.ClipId) || string.IsNullOrWhiteSpace(p.Title)) continue;
                    p.NextAttemptUtc = p.NextAttemptUtc?.ToUniversalTime();
                    _patches.Add(p);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Cloud upload queue could not be loaded", ex);
        }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_queuePath)!);
            var file = new QueueFile { Uploads = _uploads.ToList(), Patches = _patches.ToList() };
            string tmp = _queuePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, JsonOpts));
            File.Move(tmp, _queuePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Cloud upload queue could not be saved", ex);
        }
    }

    private void Save() { lock (_gate) SaveLocked(); }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch (Exception ex) { Log.Warn("Cloud queue Changed handler failed", ex); }
    }

    private void Signal()
    {
        try { _signal.Release(); } catch (SemaphoreFullException) { /* already signalled */ } catch (ObjectDisposedException) { /* closing */ }
    }

    public void Start()
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_worker != null && !_worker.IsCompleted) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _worker = Task.Run(() => WorkerLoopAsync(ct));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? worker;
        lock (_gate)
        {
            cts = _cts;
            worker = _worker;
            _cts = null;
            _worker = null;
        }
        try { cts?.Cancel(); } catch { /* ignore */ }
        if (worker != null && worker.Id != Environment.CurrentManagedThreadId)
        {
            try { worker.Wait(1500); } catch { /* ignore */ }
        }
        cts?.Dispose();
        lock (_gate) { _activeClipId = null; _activeProgress = 0; }
    }

    public void Pause(bool paused)
    {
        lock (_gate) _paused = paused;
        RaiseChanged();
        Signal();
    }

    public void Enqueue(string filePath, string clipId)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(clipId)) return;
        lock (_gate)
        {
            var existing = _uploads.FirstOrDefault(u => string.Equals(u.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                _uploads.Add(new QueueUpload { ClipId = clipId, FilePath = filePath });
            }
            else
            {
                existing.FilePath = filePath;
                existing.NextAttemptUtc = null;
                existing.LastError = null;
                existing.Attempts = 0;
                existing.Failed = false;
            }
            SaveLocked();
        }
        RaiseChanged();
        Signal();
    }

    public void EnqueuePatch(string clipId, string title)
    {
        if (string.IsNullOrWhiteSpace(clipId) || string.IsNullOrWhiteSpace(title)) return;
        lock (_gate)
        {
            var existing = _patches.FirstOrDefault(p => string.Equals(p.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                _patches.Add(new QueuePatch { ClipId = clipId, Title = title.Trim() });
            }
            else
            {
                existing.Title = title.Trim();
                existing.NextAttemptUtc = null;
                existing.LastError = null;
                existing.Attempts = 0;
                existing.Failed = false;
            }
            SaveLocked();
        }
        RaiseChanged();
        Signal();
    }

    public void RemoveUpload(string clipId)
    {
        lock (_gate)
        {
            int removed = _uploads.RemoveAll(u => string.Equals(u.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return;
            SaveLocked();
        }
        RaiseChanged();
    }

    public void RemovePatch(string clipId)
    {
        lock (_gate)
        {
            int removed = _patches.RemoveAll(p => string.Equals(p.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return;
            SaveLocked();
        }
        RaiseChanged();
    }

    public void RetryNow(string? clipId = null)
    {
        lock (_gate)
        {
            foreach (var u in _uploads)
            {
                if (clipId == null || string.Equals(u.ClipId, clipId, StringComparison.OrdinalIgnoreCase))
                { u.NextAttemptUtc = null; u.Attempts = 0; u.Failed = false; u.LastError = null; }
            }
            foreach (var p in _patches)
            {
                if (clipId == null || string.Equals(p.ClipId, clipId, StringComparison.OrdinalIgnoreCase))
                { p.NextAttemptUtc = null; p.Attempts = 0; p.Failed = false; p.LastError = null; }
            }
            SaveLocked();
        }
        RaiseChanged();
        Signal();
    }

    /// <summary>Removes uploads/renames that failed permanently (e.g. audio-only clips, rejected by the server).</summary>
    public void ClearFailed()
    {
        lock (_gate)
        {
            int removed = _uploads.RemoveAll(u => u.Failed) + _patches.RemoveAll(p => p.Failed);
            if (removed == 0) return;
            SaveLocked();
        }
        RaiseChanged();
    }

    public bool HasPendingUpload(string clipId)
    {
        lock (_gate) return _uploads.Any(u => string.Equals(u.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasPendingPatch(string clipId)
    {
        lock (_gate) return _patches.Any(p => string.Equals(p.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
    }

    public CloudClipQueueStatus GetStatus(string clipId)
    {
        lock (_gate)
        {
            var u = _uploads.FirstOrDefault(x => string.Equals(x.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
            var p = _patches.FirstOrDefault(x => string.Equals(x.ClipId, clipId, StringComparison.OrdinalIgnoreCase));
            bool uploading = u != null && string.Equals(_activeClipId, clipId, StringComparison.OrdinalIgnoreCase);
            if (u != null)
            {
                string state = u.Failed ? "Upload failed" : uploading ? $"Uploading {Math.Clamp(_activeProgress, 0, 100):0}%" : u.Attempts > 0 ? "Upload waiting - retrying" : "Upload queued";
                return new CloudClipQueueStatus { Pending = true, Uploading = uploading, Progress = uploading ? _activeProgress : 0, State = state, Error = u.LastError, Attempts = u.Attempts, NextAttemptUtc = u.NextAttemptUtc };
            }
            if (p != null)
                return new CloudClipQueueStatus { Pending = false, State = p.Failed ? "Rename failed" : "Renaming queued", Error = p.LastError, Attempts = p.Attempts, NextAttemptUtc = p.NextAttemptUtc };
            return new CloudClipQueueStatus();
        }
    }

    public CloudQueueSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new CloudQueueSnapshot
            {
                Paused = _paused,
                ActiveClipId = _activeClipId,
                Progress = _activeProgress,
                PatchCount = _patches.Count,
                Uploads = _uploads.Select(u => new CloudQueueUploadInfo
                {
                    ClipId = u.ClipId,
                    FileName = Path.GetFileName(u.FilePath),
                    State = u.Failed ? "failed" : string.Equals(_activeClipId, u.ClipId, StringComparison.OrdinalIgnoreCase) ? "uploading" : u.Attempts > 0 ? "waiting" : "queued",
                    Progress = string.Equals(_activeClipId, u.ClipId, StringComparison.OrdinalIgnoreCase) ? _activeProgress : 0,
                    Attempts = u.Attempts,
                    LastError = u.LastError,
                    NextAttemptUtc = u.NextAttemptUtc,
                    Failed = u.Failed
                }).ToList()
            };
        }
    }

    private static TimeSpan Backoff(int attempts, Exception ex)
    {
        int seconds = attempts switch { <= 1 => 5, 2 => 30, 3 => 120, _ => 600 };
        if (ex is CloudApiException ce && ce.Code == "lan_only") seconds = 5;
        else if (ex is CloudApiException ce2 && ce2.IsAuthError) seconds = Math.Max(seconds, 120);
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Permanent 4xx responses (e.g. "no_video" for audio-only clips) must not retry forever.</summary>
    private static bool IsPermanentFailure(Exception ex) =>
        ex is CloudApiException ce && ce.StatusCode is >= 400 and < 500 and not 408 and not 425 and not 429;

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        Log.Info("Cloud queue worker started.");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                QueuePatch? patch = null;
                QueueUpload? upload = null;
                var settings = _settings();
                bool paused;
                lock (_gate)
                {
                    paused = _paused || !settings.Cloud.Enabled;
                    if (!paused)
                    {
                        var now = DateTime.UtcNow;
                        var p = _patches.FirstOrDefault(x => !x.Failed && (x.NextAttemptUtc == null || x.NextAttemptUtc <= now));
                        if (p != null)
                        {
                            patch = p;
                            _patches.Remove(p);
                        }
                        else
                        {
                            var u = _uploads.FirstOrDefault(x => !x.Failed && (x.NextAttemptUtc == null || x.NextAttemptUtc <= now));
                            if (u != null)
                            {
                                upload = u;
                                _activeClipId = u.ClipId;
                                _activeProgress = 0;
                            }
                        }
                    }
                }

                if (patch != null) { await RunPatchAsync(patch, ct).ConfigureAwait(false); continue; }
                if (upload != null) { await RunUploadAsync(upload, settings, ct).ConfigureAwait(false); continue; }

                try { await _signal.WaitAsync(TimeSpan.FromMilliseconds(400), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* shutdown */ }
        catch (Exception ex) { Log.Error("Cloud queue worker crashed", ex); }
        finally { Log.Info("Cloud queue worker stopped."); }
    }

    private async Task RunUploadAsync(QueueUpload item, AppSettings settings, CancellationToken ct)
    {
        try
        {
            if (settings.Cloud.UploadOnlyOnLan)
            {
                await _client.ResolveBaseUrlAsync(forUpload: true, ct).ConfigureAwait(false);
                string lan = (settings.Cloud.LanUrl ?? string.Empty).Trim().TrimEnd('/');
                if (lan.Length == 0 || !string.Equals(_client.CurrentBaseUrl, lan, StringComparison.OrdinalIgnoreCase))
                    throw new CloudApiException(0, "lan_only", "Waiting for the LAN URL (uploads only on LAN).");
            }
            if (!File.Exists(item.FilePath))
            {
                lock (_gate) { _uploads.Remove(item); _activeClipId = null; _activeProgress = 0; SaveLocked(); }
                RaiseChanged();
                return;
            }
            var progress = new Progress<double>(p =>
            {
                lock (_gate) _activeProgress = Math.Clamp(p, 0, 100);
                var now = DateTime.UtcNow;
                if ((now - _lastProgressRaiseUtc).TotalMilliseconds < 200 && p < 100) return;
                _lastProgressRaiseUtc = now;
                RaiseChanged();
            });
            var dto = await _client.UploadAsync(item.FilePath, item.ClipId, progress, ct).ConfigureAwait(false);
            lock (_gate)
            {
                _uploads.Remove(item);
                _activeClipId = null;
                _activeProgress = 0;
                SaveLocked();
            }
            Log.Info($"Cloud upload complete: {item.ClipId} ({dto.SizeBytes} bytes)");
            RaiseChanged();
            try { UploadCompleted?.Invoke(new CloudUploadCompleted { ClipId = item.ClipId, FilePath = item.FilePath, Sha256 = dto.Sha256, CloudClip = dto }); }
            catch (Exception ex) { Log.Warn("Cloud UploadCompleted handler failed", ex); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_gate) { _activeClipId = null; _activeProgress = 0; }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _activeClipId = null;
                _activeProgress = 0;
                if (!File.Exists(item.FilePath))
                {
                    _uploads.Remove(item);
                    Log.Warn("Cloud upload dropped because the file no longer exists: " + item.ClipId);
                }
                else if (IsPermanentFailure(ex))
                {
                    item.Failed = true;
                    item.Attempts++;
                    item.LastError = ex.Message;
                    item.NextAttemptUtc = null;
                }
                else
                {
                    item.Attempts++;
                    item.LastError = ex.Message;
                    item.NextAttemptUtc = DateTime.UtcNow + Backoff(item.Attempts, ex);
                }
                SaveLocked();
            }
            Log.Warn($"Cloud upload failed for {item.ClipId} (attempt {item.Attempts}, permanent={item.Failed}): {ex.Message}");
            RaiseChanged();
        }
    }

    private async Task RunPatchAsync(QueuePatch item, CancellationToken ct)
    {
        try
        {
            var dto = await _client.PatchTitleAsync(item.ClipId, item.Title, ct).ConfigureAwait(false);
            lock (_gate) SaveLocked();
            Log.Info($"Cloud rename sent: {item.ClipId} -> '{item.Title}'");
            RaiseChanged();
            try { PatchCompleted?.Invoke(new CloudPatchCompleted { ClipId = item.ClipId, Title = item.Title, CloudClip = dto }); }
            catch (Exception ex) { Log.Warn("Cloud PatchCompleted handler failed", ex); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_gate) { _patches.Insert(0, item); SaveLocked(); }
        }
        catch (CloudApiException ex) when (ex.StatusCode is 404 or 410)
        {
            // Clip no longer exists in the cloud – drop the queued rename instead of retrying forever.
            Log.Warn($"Cloud rename dropped (clip not in cloud): {item.ClipId} – {ex.Message}");
            lock (_gate) SaveLocked();
            RaiseChanged();
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                item.Attempts++;
                item.LastError = ex.Message;
                if (IsPermanentFailure(ex)) { item.Failed = true; item.NextAttemptUtc = null; }
                else item.NextAttemptUtc = DateTime.UtcNow + Backoff(item.Attempts, ex);
                _patches.Insert(0, item);
                SaveLocked();
            }
            Log.Warn($"Cloud rename failed for {item.ClipId} (attempt {item.Attempts}): {ex.Message}");
            RaiseChanged();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _signal.Dispose();
    }
}
