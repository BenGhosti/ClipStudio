using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal class RoundedPanel : Panel
{
    private int _radius = 16;
    private Color _fillColor = Theme.Card;
    private Color _borderColor = Theme.Border;
    private float _borderWidth = 1f;

    [DefaultValue(16)]
    public int Radius
    {
        get => _radius;
        set { _radius = value; Invalidate(); }
    }

    public Color FillColor
    {
        get => _fillColor;
        set { _fillColor = value; Invalidate(); }
    }

    public Color BorderColor
    {
        get => _borderColor;
        set { _borderColor = value; Invalidate(); }
    }

    public float BorderWidth
    {
        get => _borderWidth;
        set { _borderWidth = value; Invalidate(); }
    }

    public RoundedPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Hintergrund wird komplett in OnPaint gezeichnet.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float inset = Math.Max(0.5f, _borderWidth / 2f);
        var rect = new RectangleF(inset, inset, Width - inset * 2f, Height - inset * 2f);
        float r = Theme.S(this, _radius);
        using var path = Theme.RoundRect(rect, r);
        using var fill = new SolidBrush(_fillColor);
        g.FillPath(fill, path);
        if (_borderWidth > 0f)
        {
            using var pen = new Pen(_borderColor, _borderWidth);
            g.DrawPath(pen, path);
        }
    }
}
