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
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        // Manual click/drag handling: convert double-click messages to normal presses. A rapid second click must set
        // the slider to the clicked position (or continue a drag) instead of snapping to 100 % or being swallowed.
        SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
        TabStop = true;
        Cursor = Cursors.Hand;
        Size = new Size(Theme.S(this, 200), Theme.S(this, 22));
    }

    public void SetValueSilent(int value)
    {
        _value = Math.Clamp(value, Minimum, Maximum);
        Invalidate();
    }

    private float ThumbRadius => Theme.F(this, 6.5f);
    private float TrackLeft => ThumbRadius + Theme.F(this, 1f);
    private float TrackRight => Width - ThumbRadius - Theme.F(this, 1f);
    private float TrackWidth => Math.Max(1f, TrackRight - TrackLeft);

    private int ValueFromX(int x)
    {
        float t = (x - TrackLeft) / TrackWidth;
        t = Math.Clamp(t, 0f, 1f);
        return (int)Math.Round(Minimum + t * (Maximum - Minimum));
    }

    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonDoubleClick = 0x0203;

    protected override void WndProc(ref Message m)
    {
        // Windows sends WM_LBUTTONDBLCLK instead of WM_LBUTTONDOWN for the second rapid click. Normalize it so every
        // click positions the thumb at the cursor and can drag immediately.
        if (m.Msg == WmLeftButtonDoubleClick) m.Msg = WmLeftButtonDown;
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled) return;
        Focus();
        _dragging = true;
        try { Capture = true; } catch { /* no handle in synthetic tests */ }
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
            if (Capture) { try { Capture = false; } catch { /* ignore */ } }
            Invalidate();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && _dragging && Control.MouseButtons == MouseButtons.None)
        {
            _dragging = false;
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
        if (Capture) { try { Capture = false; } catch { /* ignore */ } }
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
        float trackH = Theme.F(this, 6f);

        float ratio = (float)(_value - Minimum) / Math.Max(1, Maximum - Minimum);
        float thumbX = left + ratio * TrackWidth;

        // Clean pill track with a subtle inner edge so it reads as a slider, not as a thin stray line.
        var trackRect = new RectangleF(left, cy - trackH / 2f, right - left, trackH);
        Theme.FillRound(g, Enabled ? Theme.Input : Theme.Blend(Theme.Input, BackColor, 0.35f), trackRect, trackH / 2f);
        if (Enabled)
            Theme.DrawRound(g, Theme.Alpha(Color.White, 14), 1f, new RectangleF(left + 0.5f, cy - trackH / 2f + 0.5f, right - left - 1f, trackH - 1f), trackH / 2f);

        Color fillColor = Enabled ? _accentColor : Theme.Blend(_accentColor, BackColor, 0.65f);
        if (ratio > 0.001f)
        {
            var fillRect = new RectangleF(left, cy - trackH / 2f, Math.Max(trackH, thumbX - left), trackH);
            Theme.FillRound(g, fillColor, fillRect, trackH / 2f);
        }

        // 100 % reference mark (only ranges like 0..200 %): small, crisp notch instead of a blurry line through the track.
        float centerRatio = (100f - Minimum) / Math.Max(1, Maximum - Minimum);
        if (Enabled && centerRatio > 0.02f && centerRatio < 0.98f)
        {
            float mx = left + centerRatio * TrackWidth;
            Color markColor = thumbX >= mx ? Theme.Alpha(Color.White, 115) : Theme.Alpha(Theme.TextMuted, 130);
            Theme.FillRound(g, markColor, new RectangleF(mx - Theme.F(this, 1f), cy - trackH / 2f - Theme.F(this, 2.5f), Theme.F(this, 2f), trackH + Theme.F(this, 5f)), Theme.F(this, 1f));
        }

        // Thumb: crisp accent ring + white centre; soft glow only while hovered / dragged / focused.
        float thumbR = (_hover || _dragging || Focused) && Enabled ? r + Theme.F(this, 0.7f) : r;
        var thumbRect = new RectangleF(thumbX - thumbR, cy - thumbR, thumbR * 2f, thumbR * 2f);
        if (Enabled)
        {
            if (_dragging || _hover || Focused)
            {
                float glowR = thumbR + Theme.F(this, 3.5f);
                using var glow = new SolidBrush(Theme.Alpha(_accentColor, _dragging ? 62 : 32));
                g.FillEllipse(glow, thumbX - glowR, cy - glowR, glowR * 2f, glowR * 2f);
            }
            using (var shadow = new SolidBrush(Color.FromArgb(85, 0, 0, 0)))
                g.FillEllipse(shadow, thumbRect.X, thumbRect.Y + Theme.F(this, 1.2f), thumbRect.Width, thumbRect.Height);
            float ringR = thumbR + Theme.F(this, 1.8f);
            using (var ringBrush = new SolidBrush(_accentColor))
                g.FillEllipse(ringBrush, thumbX - ringR, cy - ringR, ringR * 2f, ringR * 2f);
            using var tb = new SolidBrush(Color.White);
            g.FillEllipse(tb, thumbRect);
        }
        else
        {
            using var tb = new SolidBrush(Theme.Blend(Theme.TextMuted, BackColor, 0.45f));
            g.FillEllipse(tb, thumbRect);
        }
    }
}
