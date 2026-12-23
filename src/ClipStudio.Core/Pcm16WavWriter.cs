using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>Schreibt eine 48-kHz/16-Bit/Stereo-PCM-WAV-Datei mit TPDF-Dither.</summary>
internal sealed class Pcm16WavWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly short[] _pcmBuffer = new short[8192];
    private long _framesWritten;
    private ulong _rng;
    private bool _disposed;

    public string Path { get; }

    public Pcm16WavWriter(string path)
    {
        Path = path;
        var dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 256 * 1024, FileOptions.None);
        _rng = 0x9E3779B97F4A7C15UL ^ (ulong)Environment.TickCount64 ^ ((ulong)path.GetHashCode() << 32) ^ (ulong)path.Length;
        if (_rng == 0) _rng = 0x123456789ABCDEFUL;
        WriteHeader(0);
    }

    /// <summary>Schreibt interleaved Float32-Samples (Stereo) als 16-Bit-PCM.</summary>
    public void WriteFloats(ReadOnlySpan<float> interleaved, float gain = 1f)
    {
        int total = interleaved.Length;
        int offset = 0;
        while (offset < total)
        {
            int n = Math.Min(_pcmBuffer.Length, total - offset);
            for (int i = 0; i < n; i++)
            {
                double x = interleaved[offset + i] * gain * 32767.0;
                // TPDF-Dither (2 Zufallszahlen, ±1 LSB) vor dem Runden.
                double dither = NextDouble() - NextDouble();
                int v = (int)Math.Round(x + dither);
                if (v > 32767) v = 32767;
                else if (v < -32768) v = -32768;
                _pcmBuffer[i] = (short)v;
            }
            _stream.Write(MemoryMarshal.AsBytes(_pcmBuffer.AsSpan(0, n)));
            offset += n;
        }
        _framesWritten += interleaved.Length / AudioConst.Channels;
    }

    private double NextDouble()
    {
        // xorshift64*
        ulong x = _rng;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        _rng = x;
        ulong r = x * 2685821657736338717UL;
        return (r >> 11) * (1.0 / 9007199254740992.0);
    }

    private void WriteHeader(uint dataBytes)
    {
        Span<byte> h = stackalloc byte[44];
        WriteAscii(h, 0, "RIFF");
        WriteU32(h, 4, 36u + dataBytes);
        WriteAscii(h, 8, "WAVE");
        WriteAscii(h, 12, "fmt ");
        WriteU32(h, 16, 16);
        WriteU16(h, 20, 1); // PCM
        WriteU16(h, 22, AudioConst.Channels);
        WriteU32(h, 24, AudioConst.SampleRate);
        WriteU32(h, 28, AudioConst.SampleRate * AudioConst.Channels * 2);
        WriteU16(h, 32, AudioConst.Channels * 2);
        WriteU16(h, 34, 16);
        WriteAscii(h, 36, "data");
        WriteU32(h, 40, dataBytes);
        _stream.Write(h);
    }

    private static void WriteAscii(Span<byte> b, int offset, string s)
    {
        for (int i = 0; i < s.Length; i++) b[offset + i] = (byte)s[i];
    }

    private static void WriteU16(Span<byte> b, int o, int v)
    {
        b[o] = (byte)(v & 0xFF);
        b[o + 1] = (byte)((v >> 8) & 0xFF);
    }

    private static void WriteU32(Span<byte> b, int o, uint v)
    {
        b[o] = (byte)(v & 0xFF);
        b[o + 1] = (byte)((v >> 8) & 0xFF);
        b[o + 2] = (byte)((v >> 16) & 0xFF);
        b[o + 3] = (byte)((v >> 24) & 0xFF);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            long dataBytes = _framesWritten * AudioConst.Channels * 2;
            if (dataBytes > uint.MaxValue - 36)
            {
                throw new InvalidOperationException("Der Clip ist für eine WAV-Datei zu lang (4-GB-Grenze).");
            }
            _stream.Flush();
            _stream.Seek(0, SeekOrigin.Begin);
            WriteHeader((uint)dataBytes);
            _stream.Flush();
        }
        finally
        {
            _stream.Dispose();
        }
    }
}
