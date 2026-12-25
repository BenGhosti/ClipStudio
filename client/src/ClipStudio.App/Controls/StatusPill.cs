using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal class StatusPill : Control
{
    private Color _dotColor = Theme.TextMuted;
    private bool _pulsing;
    private float _pulse = 0.5f;

    public StatusPill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        Font = Theme.FontPill;
        TabStop = false;
        Height = Theme.S(this, 30);
        Width = Theme.S(this, 150);
    }

    public void SetState(string text, Color dotColor, bool pulsing)
    {
        Text = text;
        _dotColor = dotColor;
        _pulsing = pulsing;
        using var g = CreateGraphics();
        var size = TextRenderer.MeasureText(text, Font, new Size(2000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        Width = Theme.S(this, 14) + Theme.S(this, 8) + Theme.S(this, 8) + size.Width + Theme.S(this, 14);
        Invalidate();
    }

    public void SetPulse(float pulse01)
    {
        if (!_pulsing) return;
        _pulse = Math.Clamp(pulse01, 0f, 1f);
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

        float w = Width - 2f;
        float h = Height - 2f;
        var rect = new RectangleF(1f, 1f, w, h);
        float radius = h / 2f;

        Color fill = Theme.Alpha(_dotColor, 22);
        Color border = Theme.Alpha(_dotColor, 58);
        using (var path = Theme.RoundRect(rect, radius))
        {
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, path);
            using var pen = new Pen(border, 1f);
            g.DrawPath(pen, path);
        }

        float dotR = Theme.F(this, 3.6f);
        float cx = Theme.S(this, 15);
        float cy = Height / 2f;
        if (_pulsing)
        {
            float ring = (_pulse + 0.2f) % 1f;
            float rr = dotR + ring * Theme.F(this, 6f);
            using var halo = new SolidBrush(Theme.Alpha(_dotColor, (int)(85 * (1f - ring))));
            g.FillEllipse(halo, cx - rr, cy - rr, rr * 2f, rr * 2f);
        }
        using (var db = new SolidBrush(_dotColor))
        {
            g.FillEllipse(db, cx - dotR, cy - dotR, dotR * 2f, dotR * 2f);
        }

        var textRect = new Rectangle(Theme.S(this, 27), 0, Width - Theme.S(this, 27) - Theme.S(this, 10), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, Theme.Text, Theme.LeftCenter);
    }
}
