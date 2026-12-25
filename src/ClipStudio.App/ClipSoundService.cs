using System.Globalization;
using System.Text;
using ClipStudio.Core;
using NAudio.Wave;

namespace ClipStudio.App;

/// <summary>
/// Spielt den kurzen Clip-Sound (eingebauter sanfter Pop oder eigene WAV/MP3/OGG-Datei).
/// Die LautstÃ¤rke kommt aus den Einstellungen; die PC-Aufnahme wird vom Host fÃ¼r die
/// Sounddauer stummgeschaltet, damit der Sound nicht in der PC-Spur landet.
/// </summary>
internal sealed class ClipSoundService : IDisposable
{
    private WaveOut? _output;
    private AudioFileReader? _reader;
    private readonly object _gate = new();

    public string BuiltInWavPath => Path.Combine(AppPaths.CacheDir, "sounds", "clip_pop.wav");

    public void EnsureBuiltIn()
    {
        try
        {
            string path = BuiltInWavPath;
            if (File.Exists(path) && new FileInfo(path).Length > 1000) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            const int sr = 48000;
            double dur = 0.24;
            int frames = (int)(sr * dur);
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);
            int dataBytes = frames * 2 * 2;
            bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + dataBytes); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)2);
            bw.Write(sr); bw.Write(sr * 4); bw.Write((short)4); bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(dataBytes);
            for (int i = 0; i < frames; i++)
            {
                double t = i / (double)sr;
                // Sanfter zweistufiger Pop (880 Hz -> 1320 Hz) mit schnellem Ausklang
                double f = t < 0.09 ? 880.0 : 1320.0;
                double localT = t < 0.09 ? t : t - 0.09;
                double envA = Math.Exp(-localT * 26.0);
                double env = t < 0.09 ? envA : envA * 0.8 * Math.Min(1.0, t / 0.02) * Math.Exp(-localT * 18.0);
                double fade = Math.Min(1.0, (dur - t) / 0.02);
                double sample = Math.Sin(2 * Math.PI * f * t) * env * 0.32 * Math.Clamp(fade, 0, 1);
                short s = (short)Math.Clamp((int)Math.Round(sample * 32767.0), -32768, 32767);
                bw.Write(s); bw.Write(s);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Eingebauter Clip-Sound konnte nicht erzeugt werden", ex);
        }
    }

    public string ResolveSource(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.ClipSoundPath) && File.Exists(settings.ClipSoundPath)) return settings.ClipSoundPath;
        EnsureBuiltIn();
        return BuiltInWavPath;
    }

    public double GetDurationSeconds(AppSettings settings)
    {
        try
        {
            string path = ResolveSource(settings);
            if (!File.Exists(path)) return 0.25;
            using var reader = new AudioFileReader(path);
            return Math.Clamp(reader.TotalTime.TotalSeconds, 0.05, 3.0);
        }
        catch
        {
            return 0.25;
        }
    }

    /// <summary>Spielt den Sound asynchron (nicht blockierend) und liefert die Dauer in Sekunden.</summary>
    public double Play(AppSettings settings, bool preview = false)
    {
        if (!preview && (!settings.ClipSoundEnabled || settings.ClipSoundVolume <= 0)) return 0;
        if (preview && settings.ClipSoundVolume <= 0) return 0;
        string path = ResolveSource(settings);
        if (!File.Exists(path)) return 0;
        try
        {
            Stop();
            var reader = new AudioFileReader(path);
            var output = new WaveOut();
            reader.Volume = Math.Clamp(settings.ClipSoundVolume / 100f, 0f, 1f) * 0.9f;
            output.Init(reader);
            output.PlaybackStopped += (_, _) =>
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_output, output)) { _output = null; _reader = null; }
                }
                try { output.Dispose(); } catch { /* egal */ }
                try { reader.Dispose(); } catch { /* egal */ }
            };
            lock (_gate)
            {
                _output = output;
                _reader = reader;
            }
            output.Play();
            return Math.Clamp(reader.TotalTime.TotalSeconds, 0.05, 3.0);
        }
        catch (Exception ex)
        {
            Log.Warn("Clip-Sound konnte nicht abgespielt werden: " + path, ex);
            return 0;
        }
    }

    public void Stop()
    {
        WaveOut? output;
        lock (_gate)
        {
            output = _output;
            _output = null;
            _reader = null;
        }
        if (output != null)
        {
            try { output.Stop(); } catch { /* egal */ }
        }
    }

    public void Dispose() => Stop();
}
