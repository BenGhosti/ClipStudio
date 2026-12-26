using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

/// <summary>
/// Click into the field and press a key or key combination – the shortcut is captured immediately.
/// Esc cancels recording; pure letter/digit keys without a modifier are rejected by the owner.
/// </summary>
internal sealed class HotkeyCaptureBox : Control
{
    private uint _modifiers;
    private uint _key = 0x78;
    private bool _capturing;
    private bool _hover;

    public event Action<uint, uint>? HotkeyCaptured;

    public HotkeyCaptureBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Card;
        TabStop = true;
        Cursor = Cursors.Hand;
        Height = Theme.S(this, 36);
    }

    public void SetHotkey(uint modifiers, uint key)
    {
        _modifiers = modifiers & 0xF;
        _key = key;
        _capturing = false;
        Invalidate();
    }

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

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _capturing = true;
        Invalidate();
    }

    protected override void OnEnter(EventArgs e) { base.OnEnter(e); Invalidate(); }
    protected override void OnLeave(EventArgs e) { base.OnLeave(e); _capturing = false; Invalidate(); }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!_capturing && e.KeyCode is not (Keys.Enter or Keys.Space)) return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        if (!_capturing)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { _capturing = true; Invalidate(); }
            return;
        }
        if (e.KeyCode == Keys.Escape)
        {
            _capturing = false;
            Invalidate();
            return;
        }
        // Wait for the actual key while only modifier keys are held.
        if (e.KeyCode is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or
            Keys.Menu or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin)
            return;

        uint mods = 0;
        if ((e.Modifiers & Keys.Control) != 0) mods |= HotkeyHelper.ModControl;
        if ((e.Modifiers & Keys.Alt) != 0) mods |= HotkeyHelper.ModAlt;
        if ((e.Modifiers & Keys.Shift) != 0) mods |= HotkeyHelper.ModShift;
        uint vk = (uint)e.KeyCode;
        _modifiers = mods;
        _key = vk;
        _capturing = false;
        Invalidate();
        HotkeyCaptured?.Invoke(mods, vk);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_capturing) e.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        bool active = _capturing || Focused;
        using (var path = Round(rect, Theme.S(this, 10)))
        {
            using var fill = new SolidBrush(Theme.Input);
            g.FillPath(fill, path);
            using var pen = new Pen(_capturing ? Theme.Amber : active ? Theme.Accent : (_hover ? Theme.Border : Theme.BorderSoft), active ? 1.6f : 1f);
            g.DrawPath(pen, path);
        }
        string text = _capturing ? "Press a key combination… (Esc cancels)" : HotkeyHelper.Format(_modifiers, _key);
        Color color = _capturing ? Theme.Amber : Theme.Text;
        TextRenderer.DrawText(g, text, Theme.FontButtonSmall, new Rectangle(Theme.S(this, 12), 0, Width - Theme.S(this, 24), Height), color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
