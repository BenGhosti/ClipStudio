using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

/// <summary>Horizontal dBFS level bar with threshold marker and optional peak marker (mic live/clap test).</summary>
internal sealed class MicLevelBar : Control
{
    private const double MinDb = -70, MaxDb = 0;
    private double _levelDb = -120, _peakDb = -120, _thresholdDb = -42;

    public MicLevelBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        TabStop = false;
    }

    public double ThresholdDb
    {
        get => _thresholdDb;
        set
        {
            double v = Math.Clamp(value, MinDb, MaxDb);
            if (Math.Abs(v - _thresholdDb) < 0.01) return;
            _thresholdDb = v;
            Invalidate();
        }
    }

    public void SetValues(double levelDb, double peakDb)
    {
        levelDb = Math.Clamp(levelDb, MinDb - 10, MaxDb);
        peakDb = Math.Clamp(peakDb, MinDb - 10, MaxDb);
        if (Math.Abs(levelDb - _levelDb) < 0.25 && Math.Abs(peakDb - _peakDb) < 0.25) return;
        _levelDb = levelDb;
        _peakDb = peakDb;
        Invalidate();
    }

    public void Reset()
    {
        _levelDb = _peakDb = -120;
        Invalidate();
    }

    private float XFor(double db)
    {
        double t = Math.Clamp((db - MinDb) / (MaxDb - MinDb), 0, 1);
        return (float)(8 + t * Math.Max(1, Width - 16));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int h = Math.Min(Theme.S(this, 14), Height);
        int y = (Height - h) / 2;
        var track = new RectangleF(6, y, Math.Max(2, Width - 12), h);
        using (var path = Theme.RoundRect(track, h / 2f))
        using (var bg = new SolidBrush(Theme.Input))
            g.FillPath(bg, path);

        if (_levelDb > MinDb)
        {
            float x0 = XFor(MinDb), x1 = XFor(_levelDb);
            if (x1 > x0 + 1)
            {
                Color color = _levelDb >= -6 ? Theme.Red : _levelDb >= -18 ? Theme.Amber : Theme.Green;
                using var fill = new SolidBrush(Theme.Alpha(color, 215));
                var clipRect = new RectangleF(track.X, track.Y, Math.Max(2, x1 - track.X - 2), track.Height);
                using var path = Theme.RoundRect(clipRect, h / 2f);
                g.FillPath(fill, path);
            }
        }
        // Threshold marker (accent line) + peak marker (white line)
        float tx = XFor(_thresholdDb);
        using (var pen = new Pen(_thresholdDb >= -20 ? Theme.Amber : Theme.Accent, Theme.S(this, 2f)))
            g.DrawLine(pen, tx, y - 3, tx, y + h + 3);
        if (_peakDb > MinDb)
        {
            float px = XFor(_peakDb);
            using var pen = new Pen(Theme.Text, Theme.S(this, 2f));
            g.DrawLine(pen, px, y - 1, px, y + h + 1);
        }
    }
}
