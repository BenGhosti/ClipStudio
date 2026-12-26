using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

/// <summary>Modern rounded search field: magnifier icon, placeholder, clear button (X) and accent focus ring.</summary>
internal sealed class SearchBox : Control
{
    private readonly TextBox _box;
    private bool _hover;
    private bool _clearHover;
    private Rectangle _clearRect;

    public new event EventHandler? TextChanged;
    public event EventHandler? Submitted;
    public event EventHandler? EscapePressed;

    public new string Text
    {
        get => _box.Text;
        set => _box.Text = value ?? string.Empty;
    }

    public string PlaceholderText
    {
        get => _box.PlaceholderText;
        set => _box.PlaceholderText = value ?? string.Empty;
    }

    public SearchBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Bg;
        TabStop = false;
        Cursor = Cursors.IBeam;
        Height = Theme.S(this, 34);

        _box = new TextBox
        {
            BorderStyle = BorderStyle.None, BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.FontBase,
            PlaceholderText = "Search clips: title, monitor, device, date …", AutoSize = false
        };
        _box.TextChanged += (_, _) => { TextChanged?.Invoke(this, EventArgs.Empty); UpdateClearRect(); PerformLayout(); Invalidate(); };
        _box.GotFocus += (_, _) => Invalidate();
        _box.LostFocus += (_, _) => Invalidate();
        _box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Submitted?.Invoke(this, EventArgs.Empty);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_box.Text.Length > 0) _box.Text = string.Empty;
                EscapePressed?.Invoke(this, EventArgs.Empty);
            }
        };
        Controls.Add(_box);
    }

    public void FocusInput() => _box.Focus();

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void UpdateClearRect()
    {
        int h = Theme.S(this, 22), w = Theme.S(this, 22);
        _clearRect = new Rectangle(Width - Theme.S(this, 9) - w, (Height - h) / 2, w, h);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_box is null) return;
        UpdateClearRect();
        int left = Theme.S(this, 38);
        int right = Theme.S(this, 10) + (_box.Text.Length > 0 ? Theme.S(this, 26) : 0);
        int boxH = _box.PreferredHeight;
        _box.Bounds = new Rectangle(left, Math.Max(0, (Height - boxH) / 2), Math.Max(20, Width - left - right), boxH);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _clearHover = false; Invalidate(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool clear = _box.Text.Length > 0 && _clearRect.Contains(e.Location);
        if (clear != _clearHover)
        {
            _clearHover = clear;
            Cursor = clear ? Cursors.Hand : Cursors.IBeam;
            Invalidate();
        }
        else if (!clear)
        {
            Cursor = Cursors.IBeam;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_box.Text.Length > 0 && _clearRect.Contains(e.Location))
        {
            _box.Text = string.Empty;
            _box.Focus();
            return;
        }
        _box.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        bool focused = _box.Focused;
        using (var path = Round(rect, Theme.S(this, 12)))
        {
            using var fill = new SolidBrush(Theme.Input);
            g.FillPath(fill, path);
            using var pen = new Pen(focused ? Theme.Accent : (_hover ? Theme.Border : Theme.BorderSoft), focused ? 1.6f : 1f);
            g.DrawPath(pen, path);
        }

        // Magnifier icon
        float icon = Theme.S(this, 14);
        float ix = Theme.S(this, 13), iy = (Height - icon) / 2f;
        Color ic = focused ? Theme.Accent : Theme.TextMuted;
        using (var pen = new Pen(ic, Math.Max(1.5f, icon * 0.11f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float r = icon * 0.62f;
            g.DrawEllipse(pen, ix, iy, r, r);
            g.DrawLine(pen, ix + r * 0.82f, iy + r * 0.82f, ix + icon, iy + icon);
        }

        // Clear (X) button
        if (_box.Text.Length > 0)
        {
            if (_clearHover)
            {
                using var bg = new SolidBrush(Theme.CardAlt);
                using var p = Round(_clearRect, Theme.S(this, 6));
                g.FillPath(bg, p);
            }
            using var xp = new Pen(_clearHover ? Theme.Text : Theme.TextMuted, Math.Max(1.4f, Theme.S(this, 1.5f))) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float pad = Theme.S(this, 7);
            g.DrawLine(xp, _clearRect.Left + pad, _clearRect.Top + pad, _clearRect.Right - pad, _clearRect.Bottom - pad);
            g.DrawLine(xp, _clearRect.Right - pad, _clearRect.Top + pad, _clearRect.Left + pad, _clearRect.Bottom - pad);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        PerformLayout();
        Invalidate();
    }
}
