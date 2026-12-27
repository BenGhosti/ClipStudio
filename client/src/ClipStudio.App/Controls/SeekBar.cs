using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

/// <summary>Schlanke Suchleiste für den Clip-Viewer (Klick/Ziehen setzt die Wiedergabeposition).</summary>
internal sealed class SeekBar : Control
{
    private double _duration;
    private double _position;
    private bool _dragging;
    private bool _hover;

    public double Duration { get => _duration; set { _duration = Math.Max(0, value); Invalidate(); } }

    public double Position
    {
        get => _position;
        set { if (!_dragging) { _position = Math.Clamp(value, 0, Math.Max(0, _duration)); Invalidate(); } }
    }

    /// <summary>Wird beim Loslassen bzw. Klick mit der Zielposition in Sekunden ausgelöst.</summary>
    public event EventHandler<double>? SeekRequested;

    public SeekBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    private double RatioFromX(int x)
    {
        int pad = Theme.S(this, 7);
        int w = Math.Max(1, Width - pad * 2);
        return Math.Clamp((x - pad) / (double)w, 0, 1);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0203) m.Msg = 0x0201;
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _duration <= 0.01) return;
        _dragging = true;
        Capture = true;
        _position = RatioFromX(e.X) * _duration;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _position = RatioFromX(e.X) * _duration;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        double p = RatioFromX(e.X) * _duration;
        _position = p;
        Invalidate();
        SeekRequested?.Invoke(this, p);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        int pad = Theme.S(this, 7);
        float h = Math.Max(4f, Theme.F(this, 5f));
        float y = Height / 2f - h / 2f;
        float w = Math.Max(2, Width - pad * 2);
        var track = new RectangleF(pad, y, w, h);
        Theme.FillRound(g, Theme.Input, track, h / 2f);
        double ratio = _duration > 0.01 ? Math.Clamp(_position / _duration, 0, 1) : 0;
        if (ratio > 0.001)
        {
            var fill = new RectangleF(pad, y, Math.Max(h, (float)(w * ratio)), h);
            Theme.FillRound(g, Theme.Accent, fill, h / 2f);
        }
        float kr = Theme.F(this, _dragging || _hover ? 8f : 6.5f);
        float kx = pad + (float)(w * ratio);
        var knob = new RectangleF(kx - kr, Height / 2f - kr, kr * 2, kr * 2);
        using var kb = new SolidBrush(_dragging ? Theme.AccentHover : Theme.Accent);
        g.FillEllipse(kb, knob);
        using var kp = new Pen(Theme.Bg, Math.Max(1.5f, Theme.F(this, 2f)));
        g.DrawEllipse(kp, knob);
    }
}
