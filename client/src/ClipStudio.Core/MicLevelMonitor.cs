using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ClipStudio.Core;

/// <summary>
/// Live microphone level meter for Settings → Preview &amp; Microphone (passive capture only, never plays audio).
/// Used for the continuous level test and the clap/impact test of the noise gate threshold.
/// </summary>
public sealed class MicLevelMonitor : IDisposable
{
    private readonly object _gate = new();
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private double _peakDb = -120, _rmsDb = -120, _maxPeakDb = -120;
    private int _disposed;

    public bool IsRunning { get { lock (_gate) return _capture != null; } }
    public double PeakDb { get { lock (_gate) return _peakDb; } }
    public double RmsDb { get { lock (_gate) return _rmsDb; } }
    public double MaxPeakDb { get { lock (_gate) return _maxPeakDb; } }

    /// <summary>Raised on the capture thread with (peak dBFS, RMS dBFS).</summary>
    public event Action<double, double>? Level;

    public void ResetPeak()
    {
        lock (_gate) _maxPeakDb = -120;
    }

    public void Start(string? micDeviceId)
    {
        Stop();
        if (Volatile.Read(ref _disposed) != 0) return;
        var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(micDeviceId))
            {
                try
                {
                    var found = enumerator.GetDevice(micDeviceId);
                    if (found.State == DeviceState.Active) device = found;
                    else found.Dispose();
                }
                catch { device = null; }
            }
            if (device == null)
            {
                try { device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia); }
                catch { device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); }
            }
            var capture = new WasapiCapture(device);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += (_, _) => { /* capture stopped externally */ };
            capture.StartRecording();
            lock (_gate)
            {
                _device = device;
                _capture = capture;
                _peakDb = _rmsDb = _maxPeakDb = -120;
            }
            device = null; // owned by the monitor now
        }
        finally
        {
            try { device?.Dispose(); } catch { /* ignore */ }
            enumerator.Dispose();
        }
    }

    public void Stop()
    {
        WasapiCapture? capture;
        MMDevice? device;
        lock (_gate)
        {
            capture = _capture;
            device = _device;
            _capture = null;
            _device = null;
            _peakDb = _rmsDb = -120;
        }
        if (capture != null)
        {
            try { capture.DataAvailable -= OnDataAvailable; } catch { /* ignore */ }
            try { capture.StopRecording(); } catch { /* ignore */ }
            try { capture.Dispose(); } catch { /* ignore */ }
        }
        try { device?.Dispose(); } catch { /* ignore */ }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        var capture = sender as WasapiCapture;
        WaveFormat? fmt = capture?.WaveFormat;
        if (fmt == null) return;
        float peak = 0f;
        double sumSq = 0;
        long count = 0;
        int channels = Math.Max(1, fmt.Channels);
        int bytesPerSample = fmt.BitsPerSample / 8;
        if (bytesPerSample <= 0) return;
        int frameBytes = bytesPerSample * channels;
        if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
        {
            for (int off = 0; off + 4 <= e.BytesRecorded; off += 4)
            {
                float v = BitConverter.ToSingle(e.Buffer, off);
                if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
                count++;
            }
        }
        else if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 16)
        {
            for (int off = 0; off + 2 <= e.BytesRecorded; off += 2)
            {
                short s = BitConverter.ToInt16(e.Buffer, off);
                float v = s / 32768f;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
                count++;
            }
        }
        else if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 24)
        {
            for (int off = 0; off + 3 <= e.BytesRecorded; off += 3)
            {
                int s = e.Buffer[off] | (e.Buffer[off + 1] << 8) | ((sbyte)e.Buffer[off + 2] << 16);
                float v = s / 8388608f;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
                count++;
            }
        }
        else if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 32)
        {
            for (int off = 0; off + 4 <= e.BytesRecorded; off += 4)
            {
                int s = BitConverter.ToInt32(e.Buffer, off);
                float v = s / 2147483648f;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
                count++;
            }
        }
        else
        {
            _ = frameBytes;
            return;
        }
        if (count == 0) return;
        double peakDb = peak > 1e-7f ? 20.0 * Math.Log10(peak) : -120.0;
        double rms = Math.Sqrt(sumSq / count);
        double rmsDb = rms > 1e-7 ? 20.0 * Math.Log10(rms) : -120.0;
        lock (_gate)
        {
            _peakDb = Math.Clamp(peakDb, -120, 0);
            _rmsDb = Math.Clamp(rmsDb, -120, 0);
            if (_peakDb > _maxPeakDb) _maxPeakDb = _peakDb;
        }
        try { Level?.Invoke(_peakDb, _rmsDb); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
    }
}
