using System.Drawing.Drawing2D;

namespace ClipStudio.App;

/// <summary>
/// Kleines, klick-durchlässiges "Clipped!"-Overlay (TopMost, ohne Fokus zu stehlen, ohne Game-Hook).
/// Wird nur kurz nach dem Clippen eingeblendet, wenn es in den Einstellungen aktiviert ist.
/// </summary>
internal sealed class ClippedOverlayForm : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly string _text;
    private readonly int _holdMs;
    private readonly int _fadeMs = 220;
    private readonly DateTime _started = DateTime.UtcNow;
    private readonly Font _font;
    private bool _closing;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
            return cp;
        }
    }

    public ClippedOverlayForm(string text, int holdMs = 1500)
    {
        _text = string.IsNullOrWhiteSpace(text) ? "Clipped!" : text;
        _holdMs = holdMs;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        _font = new Font(Theme.FontFamilySemibold, 20f, FontStyle.Regular, GraphicsUnit.Point);
        var size = TextRenderer.MeasureText(_text, _font, new Size(1000, 200), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        int w = size.Width + Theme.S(this, 64);
        int h = Theme.S(this, 68);
        ClientSize = new Size(Math.Max(Theme.S(this, 170), w), h);

        var wa = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(this);
        Location = new Point(wa.Right - Width - Theme.S(this, 36), wa.Top + Theme.S(this, 36));
        Opacity = 0;

        _timer.Tick += (_, _) => TickFade();
        Shown += (_, _) =>
        {
            using var path = Rounded(ClientRectangle);
            Region = new Region(path);
            _timer.Start();
        };
    }

    private GraphicsPath Rounded(Rectangle r)
    {
        var p = new GraphicsPath();
        int d = Theme.S(this, 20);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private void TickFade()
    {
        double elapsed = (DateTime.UtcNow - _started).TotalMilliseconds;
        double fadeIn = 180.0;
        double total = _holdMs + fadeIn + _fadeMs;
        if (elapsed >= total)
        {
            _timer.Stop();
            if (!_closing) { _closing = true; Close(); }
            return;
        }
        double op;
        if (elapsed < fadeIn) op = elapsed / fadeIn;
        else if (elapsed < fadeIn + _holdMs) op = 1.0;
        else op = Math.Max(0.0, 1.0 - (elapsed - fadeIn - _holdMs) / _fadeMs);
        Opacity = Math.Clamp(op * 0.95, 0.0, 0.95);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, ClientRectangle);
        var rect = new RectangleF(1, 1, Width - 2, Height - 2);
        Theme.FillRound(g, Theme.Card, rect, Theme.S(this, 16));
        Theme.DrawRound(g, Theme.Accent, 2f, rect, Theme.S(this, 16));
        // Akzentpunkt + Text
        float dot = Theme.F(this, 11f);
        float dotX = Theme.S(this, 22);
        float dotY = Height / 2f - dot / 2f;
        using (var db = new SolidBrush(Theme.Accent)) g.FillEllipse(db, dotX, dotY, dot, dot);
        var textRect = new Rectangle((int)(dotX + dot + Theme.S(this, 14)), 0, Width - (int)(dotX + dot + Theme.S(this, 28)), Height);
        TextRenderer.DrawText(g, _text, _font, textRect, Theme.Text, Theme.LeftCenter);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _timer.Dispose();
        try { _font.Dispose(); } catch { /* ignore */ }
        base.OnFormClosed(e);
    }
}
