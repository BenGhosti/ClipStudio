using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

internal sealed class WaveformView : Control
{
    private const int ColumnCount = 300;
    private const int TrackCount = AudioConst.SourceTrackCount;
    private readonly float[][] _columns = [.. Enumerable.Range(0, TrackCount).Select(_ => new float[ColumnCount])];
    private bool _hasData;
    private bool _active;

    public WaveformView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        TabStop = false;
    }

    public void BeginRecording()
    {
        for (int t = 0; t < TrackCount; t++) Array.Clear(_columns[t]);
        _hasData = false;
        _active = true;
        Invalidate();
    }

    public void EndRecording()
    {
        _active = false;
        Invalidate();
    }

    /// <summary>Pulls fixed audio-time waveform buckets from the engine (keeps the strip continuous even if the UI timer jitters).</summary>
    public void RefreshFromEngine(AudioEngine engine)
    {
        engine.ReadWaveColumns(ColumnCount, _columns);
        _hasData = true;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // in OnPaint
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var outer = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
        float radius = Theme.S(this, 12);
        using var path = Theme.RoundRect(outer, radius);
        using (var bg = new SolidBrush(Theme.WaveBg))
        {
            g.FillPath(bg, path);
        }
        using (var border = new Pen(Theme.BorderSoft, 1f))
        {
            g.DrawPath(border, path);
        }

        if (!_hasData)
        {
            DrawIdleHint(g);
            return;
        }

        var clipState = g.Save();
        g.SetClip(path, CombineMode.Intersect);

        int padL = Theme.S(this, 12);
        int padR = Theme.S(this, 10);
        int padTop = Theme.S(this, 5);
        int padBottom = Theme.S(this, 5);
        int labelW = Theme.S(this, 64);
        float laneH = (Height - padTop - padBottom) / (float)TrackCount;
        float waveLeft = padL + labelW + Theme.S(this, 8);
        float waveRight = Width - padR;
        float waveW = Math.Max(10f, waveRight - waveLeft);
        float step = waveW / ColumnCount;
        float barW = Math.Max(1f, step + 0.55f);
        string[] labels = ["Mic", "Discord", "Spotify", "PC"];

        g.SmoothingMode = SmoothingMode.None;

        for (int t = 0; t < TrackCount; t++)
        {
            float laneTop = padTop + t * laneH;
            float centerY = laneTop + laneH / 2f;
            Color color = Theme.TrackColors[t];

            // Label + colored dot
            float dot = Theme.F(this, 6f);
            using (var dotBrush = new SolidBrush(Theme.Alpha(color, _active ? 255 : 150)))
            {
                g.FillEllipse(dotBrush, padL, centerY - dot / 2f, dot, dot);
            }
            var labelRect = new Rectangle(padL + Theme.S(this, 11), (int)laneTop, labelW - Theme.S(this, 11), (int)Math.Ceiling(laneH));
            TextRenderer.DrawText(g, labels[t], Theme.FontTiny, labelRect, Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            // Baseline
            using (var basePen = new Pen(Theme.Alpha(Theme.Border, 95), 1f))
            {
                g.DrawLine(basePen, waveLeft, centerY, waveRight, centerY);
            }

            float halfMax = laneH * 0.43f;
            int recentStart = (int)(ColumnCount * 0.52f);
            Color oldColor = Theme.Alpha(color, _active ? 125 : 75);
            Color newColor = Theme.Alpha(color, _active ? 245 : 140);
            using var oldBrush = new SolidBrush(oldColor);
            using var newBrush = new SolidBrush(newColor);

            for (int col = 0; col < ColumnCount; col++)
            {
                float v = _columns[t][col];
                if (v <= 0.0008f) continue;
                float h = MathF.Pow(Math.Min(v, 1.4f), 0.55f) * laneH * 0.50f;
                h = Math.Clamp(h, 1.2f, halfMax);
                float x = waveLeft + col * step;
                g.FillRectangle(col >= recentStart ? newBrush : oldBrush, x, centerY - h, barW, h * 2f);
            }
        }

        g.Restore(clipState);
    }

    private void DrawIdleHint(Graphics g)
    {
        var titleRect = new Rectangle(0, Height / 2 - Theme.S(this, 17), Width, Theme.S(this, 18));
        var subRect = new Rectangle(0, Height / 2 + Theme.S(this, 2), Width, Theme.S(this, 16));
        TextRenderer.DrawText(g, "Live waveform", Theme.FontLabel, titleRect, Theme.TextMuted, Theme.CenterCenter);
        TextRenderer.DrawText(g, "Microphone, Discord, Spotify and PC Audio appear while recording", Theme.FontTiny, subRect, Theme.TextDim, Theme.CenterEllipsis);
    }
}
