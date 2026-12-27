using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal enum ButtonStyle
{
    Primary,
    Danger,
    Secondary,
    Ghost,
    Dark
}

internal class FlatButton : Control
{
    private ButtonStyle _style = ButtonStyle.Secondary;
    private AppIcon? _icon;
    private string? _badge;
    private int _radius = 11;
    private Color? _accentOverride;
    private bool _hover;
    private bool _pressed;
    private bool _mouseInside;

    public ButtonStyle Style
    {
        get => _style;
        set { _style = value; Invalidate(); }
    }

    public AppIcon? Icon
    {
        get => _icon;
        set { _icon = value; Invalidate(); }
    }

    public string? Badge
    {
        get => _badge;
        set { _badge = value; Invalidate(); }
    }

    public int Radius
    {
        get => _radius;
        set { _radius = value; Invalidate(); }
    }

    public Color? AccentOverride
    {
        get => _accentOverride;
        set { _accentOverride = value; Invalidate(); }
    }

    public int IconSize { get; set; } = 16;

    /// <summary>Optionale Farbe für Icon/Text (z. B. aktives Musiknoten-Icon = Akzentfarbe).</summary>
    public Color? ForegroundOverride { get; set; }

    public FlatButton()
    {
        // Kein StandardClick: WinForms würde sonst zusätzlich zu unserem OnMouseUp-OnClick ein zweites Click-Event feuern
        // (jeder Buttonklick käme doppelt an – z. B. Weiter/Back im Assistenten oder Export).
        // Use WinForms' mature mouse click pipeline (StandardClick) instead of firing Click manually: capture,
        // focus handling, double-click suppression and release validation are handled by the framework.
        // Manual click handling: every mouse-up inside the button is a click - including the second/third click of a
        // rapid double-click. Windows sends WM_LBUTTONDBLCLK instead of WM_LBUTTONDOWN for fast repeated clicks;
        // WndProc below converts it back to a normal button-down so no click is ever swallowed.
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        // Explicitly off: WinForms' built-in click pipeline would otherwise fire a second Click next to our OnMouseUp.
        SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
        TabStop = true;
        Cursor = Cursors.Hand;
        Font = Theme.FontButton;
        Size = new Size(Theme.S(this, 120), Theme.S(this, 36));
    }

    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonDoubleClick = 0x0203;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmLeftButtonDoubleClick) m.Msg = WmLeftButtonDown;
        base.WndProc(ref m);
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
        _mouseInside = false;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool inside = ClientRectangle.Contains(e.Location);
        if (inside != _mouseInside)
        {
            _mouseInside = inside;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            _mouseInside = true;
            try { Capture = true; } catch { /* no handle in synthetic tests */ }
            if (!Focused) Focus();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        bool wasPressed = _pressed;
        _pressed = false;
        if (Capture) { try { Capture = false; } catch { /* ignore */ } }
        Invalidate();
        if (wasPressed && Enabled && ClientRectangle.Contains(e.Location))
            OnClick(EventArgs.Empty);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && _pressed && Control.MouseButtons == MouseButtons.None)
        {
            _pressed = false;
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            _pressed = true;
            Invalidate();
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            bool wasPressed = _pressed;
            _pressed = false;
            Invalidate();
            if (wasPressed && Enabled) OnClick(EventArgs.Empty);
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        _pressed = false;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // wird in OnPaint erledigt
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var (fill, hover, pressed, border, foreground) = ResolveColors();
        if (!Enabled)
        {
            fill = Theme.Blend(Theme.CardAlt, BackColor, 0.25f);
            border = Theme.BorderSoft;
            foreground = Theme.TextDim;
        }
        else if (_pressed && _mouseInside)
        {
            fill = pressed;
        }
        else if (_hover || _mouseInside)
        {
            fill = hover;
        }
        if (Enabled && ForegroundOverride.HasValue) foreground = ForegroundOverride.Value;

        float inset = 1f;
        var rect = new RectangleF(inset, inset, Width - 2f, Height - 2f);
        float radius = Theme.S(this, _radius);
        using (var path = Theme.RoundRect(rect, radius))
        using (var brush = new SolidBrush(fill))
        {
            g.FillPath(brush, path);
            if (border != Color.Transparent)
            {
                using var pen = new Pen(border, 1f);
                g.DrawPath(pen, path);
            }
        }

        var font = Width < Theme.S(this, 74) ? Theme.FontButtonSmall : Font;
        int iconSize = Theme.S(this, IconSize);
        int gap = Theme.S(this, 7);

        bool hasText = !string.IsNullOrEmpty(Text);
        bool hasBadge = !string.IsNullOrEmpty(_badge);
        int badgeW = 0;
        const TextFormatFlags textFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

        Size badgeSize = Size.Empty;
        if (hasBadge)
        {
            badgeSize = TextRenderer.MeasureText(_badge, Theme.FontTiny, new Size(500, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            badgeW = badgeSize.Width + Theme.S(this, 12);
        }

        if (!hasText && _icon.HasValue)
        {
            var ir = new RectangleF((Width - iconSize) / 2f, (Height - iconSize) / 2f, iconSize, iconSize);
            Theme.DrawIcon(g, _icon.Value, ir, foreground);
        }
        else if (hasText)
        {
            Size textSize = TextRenderer.MeasureText(Text, font, new Size(4000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int contentW = textSize.Width + (_icon.HasValue ? iconSize + gap : 0);
            int totalW = contentW; // Text + Icon zentriert; Badge rechts
            int startX = (Width - totalW) / 2;
            if (hasBadge)
            {
                // Etwas nach links rücken, damit die Badge nicht mit dem Text kollidiert.
                int maxStart = Width - Theme.S(this, 10) - badgeW - Theme.S(this, 7) - contentW;
                startX = Math.Min(startX, Math.Max(Theme.S(this, 8), maxStart));
            }

            int x = startX;
            if (_icon.HasValue)
            {
                var ir = new RectangleF(x, (Height - iconSize) / 2f, iconSize, iconSize);
                Theme.DrawIcon(g, _icon.Value, ir, foreground);
                x += iconSize + gap;
            }

            var textRect = new Rectangle(x, 0, Math.Max(0, Width - x - (hasBadge ? badgeW + Theme.S(this, 18) : Theme.S(this, 8))), Height);
            TextRenderer.DrawText(g, Text, font, textRect, foreground, textFlags | TextFormatFlags.Left);

            if (hasBadge)
            {
                int bh = Theme.S(this, 18);
                int bw = badgeW;
                int bx = Width - Theme.S(this, 9) - bw;
                int by = (Height - bh) / 2;
                var br = new RectangleF(bx, by, bw, bh);
                Color badgeFill, badgeText;
                if (_style == ButtonStyle.Primary && Enabled)
                {
                    badgeFill = Theme.Alpha(Theme.OnAccent, 35);
                    badgeText = Theme.OnAccent;
                }
                else
                {
                    badgeFill = Theme.Alpha(Theme.Text, 18);
                    badgeText = Enabled ? Theme.TextMuted : Theme.TextDim;
                }
                Theme.FillRound(g, badgeFill, br, bh / 2f);
                TextRenderer.DrawText(g, _badge, Theme.FontTiny, Rectangle.Round(br), badgeText, Theme.CenterCenter);
            }
        }

        if (Focused && ShowFocusCues && Enabled)
        {
            var fr = new RectangleF(2.5f, 2.5f, Width - 5f, Height - 5f);
            Theme.DrawRound(g, Theme.Accent, 1.4f, fr, Math.Max(0, radius - 2));
        }
    }

    private (Color fill, Color hover, Color pressed, Color border, Color foreground) ResolveColors()
    {
        switch (_style)
        {
            case ButtonStyle.Primary:
            {
                Color accent = _accentOverride ?? Theme.Accent;
                Color hover = _accentOverride.HasValue ? Theme.Blend(accent, Color.White, 0.14f) : Theme.AccentHover;
                Color pressed = _accentOverride.HasValue ? Theme.Blend(accent, Color.Black, 0.12f) : Theme.AccentPressed;
                Color fg = accent.GetBrightness() > 0.55f ? Theme.OnAccent : Color.White;
                return (accent, hover, pressed, Color.Transparent, fg);
            }
            case ButtonStyle.Danger:
                return (Theme.Red, Theme.RedHover, Theme.RedPressed, Color.Transparent, Color.White);
            case ButtonStyle.Secondary:
                return (Theme.CardAlt, Theme.CardHover, Theme.Blend(Theme.CardAlt, Color.Black, 0.15f), Theme.Border, Theme.Text);
            case ButtonStyle.Ghost:
                return (BackColor, Theme.Blend(BackColor, Theme.Text, 0.09f), Theme.Blend(BackColor, Color.Black, 0.18f), Color.Transparent, Theme.TextMuted);
            default: // Dark
                return (Theme.Input, Theme.CardAlt, Theme.Blend(Theme.Input, Color.Black, 0.2f), Theme.Border, Theme.Text);
        }
    }
}

