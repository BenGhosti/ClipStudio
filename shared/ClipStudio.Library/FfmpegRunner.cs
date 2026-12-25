using System.Diagnostics;
using System.Text;

namespace ClipStudio.Core;

/// <summary>Result of a finished external process run.</summary>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut, bool Canceled)
{
    public bool Success => ExitCode == 0 && !TimedOut && !Canceled;
}

/// <summary>
/// Platform-neutral external process runner (FFmpeg/ffprobe) with timeout, cancellation and line callbacks.
/// Used by the cloud server for probe/thumbnail/proxy/retag jobs; the desktop app has its own longer-lived pipelines.
/// </summary>
public static class FfmpegRunner
{
    public static async Task<ProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken ct = default,
        Action<string>? onStdoutLine = null,
        Action<string>? onStderrLine = null)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var gate = new object();

        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (gate) stdout.AppendLine(e.Data);
            try { onStdoutLine?.Invoke(e.Data); } catch { /* callback must never kill the runner */ }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (gate) stderr.AppendLine(e.Data);
            try { onStderrLine?.Invoke(e.Data); } catch { /* ignore */ }
        };

        if (!proc.Start()) throw new InvalidOperationException("Process could not be started: " + executable);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        bool canceled = false, timedOut = false;
        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = ct.IsCancellationRequested;
            timedOut = !canceled && timeoutCts.IsCancellationRequested;
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { /* ignore */ }
        }

        // Give the async readers a moment to drain the pipes.
        try { proc.WaitForExit(); } catch { /* ignore */ }
        string outText, errText;
        lock (gate)
        {
            outText = stdout.ToString();
            errText = stderr.ToString();
        }
        return new ProcessResult(canceled || timedOut ? -1 : proc.ExitCode, outText, errText, timedOut, canceled);
    }
}
