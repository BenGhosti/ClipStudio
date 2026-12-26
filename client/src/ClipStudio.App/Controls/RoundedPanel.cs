using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ClipStudio.App.Controls;

internal class RoundedPanel : Panel
{
    private int _radius = 16;
    private Color _fillColor = Theme.Card;
    private Color _borderColor = Theme.Border;
    private float _borderWidth = 1f;
    private Bitmap? _bgCache;
    private int _cacheW = -1, _cacheH = -1;
    private Color _cacheFill, _cacheBorder, _cacheBg;
    private float _cacheBorderWidth = -1f;
    private int _cacheRadius = -1;

    [DefaultValue(16)]
    public int Radius
    {
        get => _radius;
        set { _radius = value; InvalidateBackground(); Invalidate(); }
    }

    public Color FillColor
    {
        get => _fillColor;
        set { _fillColor = value; InvalidateBackground(); Invalidate(); }
    }

    public Color BorderColor
    {
        get => _borderColor;
        set { _borderColor = value; InvalidateBackground(); Invalidate(); }
    }

    public float BorderWidth
    {
        get => _borderWidth;
        set { _borderWidth = value; InvalidateBackground(); Invalidate(); }
    }

    public RoundedPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }

    private void InvalidateBackground()
    {
        _bgCache?.Dispose();
        _bgCache = null;
        _cacheW = _cacheH = -1;
    }

    protected override void OnBackColorChanged(EventArgs e)
    {
        base.OnBackColorChanged(e);
        InvalidateBackground();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Hintergrund wird komplett in OnPaint gezeichnet.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 0 || Height <= 0) return;
        // Rounded backgrounds are cached as a small bitmap: repainting cards while scrolling or animating VU meters
        // then costs one blit instead of a GDI+ rounded path + fill + border every frame.
        if (_bgCache == null || _cacheW != Width || _cacheH != Height ||
            _cacheFill != _fillColor || _cacheBorder != _borderColor || _cacheBg != BackColor ||
            Math.Abs(_cacheBorderWidth - _borderWidth) > 0.001f || _cacheRadius != _radius)
        {
            InvalidateBackground();
            var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (var cg = Graphics.FromImage(bmp))
            {
                cg.SmoothingMode = SmoothingMode.AntiAlias;
                cg.Clear(BackColor);
                float inset = Math.Max(0.5f, _borderWidth / 2f);
                var rect = new RectangleF(inset, inset, Width - inset * 2f, Height - inset * 2f);
                float r = Theme.S(this, _radius);
                using var path = Theme.RoundRect(rect, r);
                using var fill = new SolidBrush(_fillColor);
                cg.FillPath(fill, path);
                if (_borderWidth > 0f)
                {
                    using var pen = new Pen(_borderColor, _borderWidth);
                    cg.DrawPath(pen, path);
                }
            }
            _bgCache = bmp;
            _cacheW = Width; _cacheH = Height;
            _cacheFill = _fillColor; _cacheBorder = _borderColor; _cacheBg = BackColor;
            _cacheBorderWidth = _borderWidth; _cacheRadius = _radius;
        }
        e.Graphics.CompositingMode = CompositingMode.SourceCopy;
        e.Graphics.DrawImageUnscaled(_bgCache, 0, 0);
        e.Graphics.CompositingMode = CompositingMode.SourceOver;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) InvalidateBackground();
        base.Dispose(disposing);
    }
}
