using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal class GainSlider : Control
{
    private int _value = 100;
    private Color _accentColor = Theme.Accent;
    private bool _hover;
    private bool _dragging;

    public event EventHandler? ValueChanged;

    public int Minimum { get; set; } = 0;
    public int Maximum { get; set; } = 200;

    public Color AccentColor
    {
        get => _accentColor;
        set { _accentColor = value; Invalidate(); }
    }

    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, Minimum, Maximum);
            if (_value == clamped) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public GainSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Size = new Size(Theme.S(this, 200), Theme.S(this, 22));
    }

    public void SetValueSilent(int value)
    {
        _value = Math.Clamp(value, Minimum, Maximum);
        Invalidate();
    }

    private float ThumbRadius => Theme.F(this, 6f);
    private float TrackLeft => ThumbRadius + Theme.F(this, 1f);
    private float TrackRight => Width - ThumbRadius - Theme.F(this, 1f);
    private float TrackWidth => Math.Max(1f, TrackRight - TrackLeft);

    private int ValueFromX(int x)
    {
        float t = (x - TrackLeft) / TrackWidth;
        t = Math.Clamp(t, 0f, 1f);
        return (int)Math.Round(Minimum + t * (Maximum - Minimum));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled) return;
        Focus();
        if (e.Clicks >= 2)
        {
            Value = 100;
            return;
        }
        _dragging = true;
        Capture = true;
        Value = ValueFromX(e.X);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging && Enabled)
        {
            Value = ValueFromX(e.X);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!Enabled) return;
        int step = ModifierKeys.HasFlag(Keys.Shift) ? 10 : 5;
        Value += Math.Sign(e.Delta) * step;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        int step = e.Shift ? 10 : 2;
        if (e.KeyCode == Keys.Left) { Value -= step; e.Handled = true; }
        else if (e.KeyCode == Keys.Right) { Value += step; e.Handled = true; }
        else if (e.KeyCode == Keys.Home) { Value = Minimum; e.Handled = true; }
        else if (e.KeyCode == Keys.End) { Value = Maximum; e.Handled = true; }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _dragging = false;
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        if (!Enabled) _dragging = false;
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

        float r = ThumbRadius;
        float cy = Height / 2f;
        float left = TrackLeft;
        float right = TrackRight;
        float trackH = Theme.F(this, 4f);

        float ratio = (float)(_value - Minimum) / Math.Max(1, Maximum - Minimum);
        float thumbX = left + ratio * TrackWidth;

        var trackRect = new RectangleF(left, cy - trackH / 2f, right - left, trackH);
        Theme.FillRound(g, Enabled ? Theme.Input : Theme.Blend(Theme.Input, BackColor, 0.3f), trackRect, trackH / 2f);

        if (ratio > 0.001f)
        {
            var fillRect = new RectangleF(left, cy - trackH / 2f, Math.Max(trackH, thumbX - left), trackH);
            Color fillColor = Enabled ? _accentColor : Theme.Blend(_accentColor, BackColor, 0.65f);
            Theme.FillRound(g, fillColor, fillRect, trackH / 2f);
        }

        // 100-%-Markierung (Standardwert)
        float centerRatio = (100f - Minimum) / Math.Max(1, Maximum - Minimum);
        if (centerRatio > 0.01f && centerRatio < 0.99f && Enabled)
        {
            float mx = left + centerRatio * TrackWidth;
            using var markPen = new Pen(Theme.Alpha(Theme.Text, 45), 1f);
            g.DrawLine(markPen, mx, cy - Theme.F(this, 5f), mx, cy + Theme.F(this, 5f));
        }

        // Thumb
        float thumbR = (_hover || _dragging) && Enabled ? r + Theme.F(this, 0.8f) : r;
        var thumbRect = new RectangleF(thumbX - thumbR, cy - thumbR, thumbR * 2f, thumbR * 2f);
        if (Enabled)
        {
            using (var halo = new SolidBrush(Theme.Alpha(_accentColor, _dragging ? 75 : 42)))
            {
                g.FillEllipse(halo, thumbX - r - Theme.F(this, 2.5f), cy - r - Theme.F(this, 2.5f), (r + Theme.F(this, 2.5f)) * 2f, (r + Theme.F(this, 2.5f)) * 2f);
            }
            using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            {
                g.FillEllipse(shadow, thumbRect.X, thumbRect.Y + Theme.F(this, 1.2f), thumbRect.Width, thumbRect.Height);
            }
            using var tb = new SolidBrush(Color.White);
            g.FillEllipse(tb, thumbRect);
            using var ring = new Pen(Theme.Alpha(_accentColor, 160), Theme.F(this, 1.2f));
            g.DrawEllipse(ring, thumbRect);
        }
        else
        {
            using var tb = new SolidBrush(Theme.Blend(Theme.TextMuted, BackColor, 0.45f));
            g.FillEllipse(tb, thumbRect);
        }
    }
}
