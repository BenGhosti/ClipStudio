using System.Threading.Channels;
using ClipStudio.Cloud.Data;

namespace ClipStudio.Cloud.Jobs;

/// <summary>SQLite-backed job queue with an in-process wake-up channel for the background worker.</summary>
public sealed class JobQueue
{
    private readonly JobRepository _jobs;
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public JobQueue(JobRepository jobs) => _jobs = jobs;

    public void Enqueue(string kind, string? clipId, string? payload = null)
    {
        _jobs.Enqueue(kind, clipId, payload);
        _wake.Writer.TryWrite(true);
    }

    public void EnqueueIfAbsent(string kind, string clipId, string? payload = null)
    {
        if (_jobs.HasActiveJob(kind, clipId)) return;
        Enqueue(kind, clipId, payload);
    }

    public async Task WaitForWorkAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            await _wake.Reader.WaitToReadAsync(cts.Token).ConfigureAwait(false);
            while (_wake.Reader.TryRead(out _)) { }
        }
        catch (OperationCanceledException)
        {
            // timeout or shutdown
        }
    }
}
