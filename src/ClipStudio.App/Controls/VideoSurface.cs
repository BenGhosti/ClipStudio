using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ClipStudio.App.Controls;

/// <summary>
/// Zeichnet die Frames eines <see cref="FfmpegMediaPlayer"/> (BGRA → Bitmap) oder einen Platzhalter.
/// Ohne Player bzw. ohne Video wird ein Platzhalter mit Icon und Text angezeigt.
/// </summary>
internal sealed class VideoSurface : Control
{
    private FfmpegMediaPlayer? _player;
    private Bitmap? _bitmap;
    private byte[] _buffer = [];
    private long _lastSeq = -1;
    private bool _hasFrame;

    public string PlaceholderTitle { get; set; } = "No video";
    public string PlaceholderSub { get; set; } = string.Empty;
    public int CornerRadius { get; set; } // logisch (wird mit Theme.S skaliert)
    public Color FillColor { get; set; } = Theme.WaveBg;
    public bool ShowPlayGlyph { get; set; }

    public VideoSurface()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        TabStop = false;
    }

    public FfmpegMediaPlayer? Player
    {
        get => _player;
        set
        {
            _player = value;
            _lastSeq = -1;
            _hasFrame = false;
            _bitmap?.Dispose();
            _bitmap = null;
            _buffer = [];
            Invalidate();
        }
    }

    /// <summary>Vom Timer aufgerufen, solange der Player läuft – zeichnet den neuesten Frame.</summary>
    public void RefreshFrame()
    {
        if (Visible && _player != null && _player.HasVideo) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var rect = new RectangleF(0, 0, Width, Height);
        if (rect.Width < 2 || rect.Height < 2) return;

        GraphicsPath? clip = null;
        if (CornerRadius > 0)
        {
            clip = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Theme.S(this, CornerRadius));
            g.SetClip(clip, CombineMode.Intersect);
        }
        try
        {
            bool drew = TryDrawFrame(g, rect);
            if (!drew && clip != null) g.ResetClip();
            if (!drew) DrawPlaceholder(g, rect);
        }
        finally
        {
            clip?.Dispose();
        }
    }

    private bool TryDrawFrame(Graphics g, RectangleF rect)
    {
        var p = _player;
        if (p == null || !p.HasVideo) return false;
        int w = p.Width, h = p.Height;
        if (_bitmap == null || _bitmap.Width != w || _bitmap.Height != h)
        {
            _bitmap?.Dispose();
            _bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            _buffer = new byte[w * h * 4];
            _lastSeq = -1;
        }
        if (p.CopyFrameTo(_buffer, ref _lastSeq))
        {
            var data = _bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                int stride = data.Stride;
                if (stride == w * 4)
                {
                    Marshal.Copy(_buffer, 0, data.Scan0, _buffer.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++) Marshal.Copy(_buffer, y * w * 4, data.Scan0 + y * stride, w * 4);
                }
            }
            finally { _bitmap.UnlockBits(data); }
            _hasFrame = true;
        }
        if (!_hasFrame) return false;
        // Seitenverhältnis erhalten (Frames sind bereits im Zielformat, hier nur sauber skaliert)
        float scale = Math.Min(rect.Width / w, rect.Height / h);
        float dw = w * scale, dh = h * scale;
        var dest = new RectangleF(rect.X + (rect.Width - dw) / 2f, rect.Y + (rect.Height - dh) / 2f, dw, dh);
        g.InterpolationMode = scale < 0.9f ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_bitmap, dest);
        return true;
    }

    private void DrawPlaceholder(Graphics g, RectangleF rect)
    {
        using (var fill = new SolidBrush(FillColor)) g.FillRectangle(fill, rect);
        if (ShowPlayGlyph && !string.IsNullOrEmpty(PlaceholderTitle))
        {
            // dezenter Play-Hinweis in der Mitte (für Vorschau-/Viewer-Flächen)
            float r = Math.Min(rect.Width, rect.Height) * 0.16f;
            r = Math.Max(18f, Math.Min(r, 44f));
            var circle = new RectangleF(rect.X + (rect.Width - 2 * r) / 2f, rect.Y + (rect.Height - 2 * r) / 2f, 2 * r, 2 * r);
            Theme.FillRound(g, Theme.Alpha(Theme.Accent, 40), circle, r);
            Theme.DrawRound(g, Theme.Alpha(Theme.Accent, 150), 1.5f, circle, r);
            var tri = new PointF[]
            {
                new(circle.X + r * 0.92f, circle.Y + r * 0.70f),
                new(circle.X + r * 0.92f, circle.Y + r * 1.30f),
                new(circle.X + r * 1.35f, circle.Y + r)
            };
            using var tb = new SolidBrush(Theme.Accent);
            g.FillPolygon(tb, tri);
        }
        if (string.IsNullOrEmpty(PlaceholderTitle) && string.IsNullOrEmpty(PlaceholderSub)) return;
        int cy = (int)(rect.Y + rect.Height / 2);
        if (!ShowPlayGlyph)
        {
            float icon = Theme.F(this, 26f);
            Theme.DrawIcon(g, AppIcon.Waveform, new RectangleF(rect.X + (rect.Width - icon) / 2f, rect.Y + rect.Height / 2f - Theme.S(this, 34), icon, icon), Theme.Alpha(Theme.Accent, 170));
            cy += Theme.S(this, 8);
        }
        else
        {
            cy += (int)(Math.Min(rect.Width, rect.Height) * 0.16f) + Theme.S(this, 14);
        }
        var titleRect = new Rectangle((int)rect.X + Theme.S(this, 10), cy - Theme.S(this, 10), (int)rect.Width - Theme.S(this, 20), Theme.S(this, 20));
        TextRenderer.DrawText(g, PlaceholderTitle, Theme.FontLabel, titleRect, Theme.TextMuted, Theme.CenterEllipsis);
        if (!string.IsNullOrEmpty(PlaceholderSub))
        {
            var subRect = new Rectangle((int)rect.X + Theme.S(this, 10), cy + Theme.S(this, 10), (int)rect.Width - Theme.S(this, 20), Theme.S(this, 18));
            TextRenderer.DrawText(g, PlaceholderSub, Theme.FontTiny, subRect, Theme.TextDim, Theme.CenterEllipsis);
        }
    }
}
