using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal sealed class DarkMenuRenderer : ToolStripRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Theme.CardAlt);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Selected || e.Item.Pressed)
        {
            var rect = new RectangleF(3f, 1f, e.Item.Width - 6f, e.Item.Height - 2f);
            Theme.FillRound(e.Graphics, Theme.CardHover, rect, 6f);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.TextDim;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border, 1f);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }
}

internal class DropdownBox : Control
{
    private readonly List<string> _items = [];
    private int _selectedIndex = -1;
    private bool _hover;
    private bool _open;
    private ContextMenuStrip? _menu;

    public event EventHandler? SelectedIndexChanged;

    public IReadOnlyList<string> Items => _items;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = _items.Count == 0 ? -1 : Math.Clamp(value, -1, _items.Count - 1);
            if (_selectedIndex == clamped) return;
            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string? SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    public DropdownBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Font = Theme.FontBase;
        Size = new Size(Theme.S(this, 160), Theme.S(this, 27));
    }

    public void SetItems(IEnumerable<string> items, int selectedIndex = -1, bool raiseEvent = false)
    {
        _items.Clear();
        _items.AddRange(items);
        _selectedIndex = _items.Count == 0 ? -1 : Math.Clamp(selectedIndex, -1, _items.Count - 1);
        Invalidate();
        if (raiseEvent) SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectIndexSilent(int index)
    {
        _selectedIndex = _items.Count == 0 ? -1 : Math.Clamp(index, -1, _items.Count - 1);
        Invalidate();
    }

    private void OpenMenu()
    {
        if (!Enabled || _items.Count == 0) return;
        CloseMenu();
        Focus();

        int desiredWidth = Width;
        foreach (var item in _items)
        {
            var sz = TextRenderer.MeasureText(item, Font, new Size(2000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            desiredWidth = Math.Max(desiredWidth, sz.Width + Theme.S(this, 34));
        }

        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            BackColor = Theme.CardAlt,
            ForeColor = Theme.Text,
            Font = Font,
            Renderer = new DarkMenuRenderer(),
            Padding = new Padding(0, Theme.S(this, 4), 0, Theme.S(this, 4)),
            DropShadowEnabled = true,
            AutoSize = false,
            MinimumSize = new Size(desiredWidth, 0),
            Size = new Size(desiredWidth, 0)
        };
        menu.Font = Font;

        int itemHeight = Theme.S(this, 30);
        for (int i = 0; i < _items.Count; i++)
        {
            int index = i;
            var mi = new ToolStripMenuItem(_items[i])
            {
                AutoSize = false,
                Width = desiredWidth - Theme.S(this, 8),
                Height = itemHeight,
                Font = Font,
                ForeColor = i == _selectedIndex ? Theme.Accent : Theme.Text,
                Padding = new Padding(Theme.S(this, 10), 0, Theme.S(this, 10), 0),
                TextAlign = ContentAlignment.MiddleLeft
            };
            mi.Click += (_, _) => SelectedIndex = index;
            menu.Items.Add(mi);
        }

        // Höhe an Inhalt anpassen (ContextMenuStrip mit AutoSize=false braucht eine explizite Höhe).
        int totalHeight = menu.Padding.Vertical + menu.Items.Count * itemHeight + Theme.S(this, 2);
        menu.Size = new Size(desiredWidth, totalHeight);
        menu.Closed += (_, _) =>
        {
            _open = false;
            if (_menu == menu) _menu = null;
            Invalidate();
            // Wichtig: Nicht innerhalb des Closed-Events entsorgen – ToolStrip greift
            // danach noch auf das Menü zu (ObjectDisposedException). Daher verzögert.
            if (IsHandleCreated)
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        try { menu.Dispose(); } catch { /* egal */ }
                    }));
                }
                catch
                {
                    try { menu.Dispose(); } catch { /* egal */ }
                }
            }
            else
            {
                try { menu.Dispose(); } catch { /* egal */ }
            }
        };

        _menu = menu;
        _open = true;
        Invalidate();
        menu.Show(this, new Point(0, Height + Theme.S(this, 4)));
    }

    private void CloseMenu()
    {
        var m = _menu;
        _menu = null;
        _open = false;
        if (m != null)
        {
            try { m.Close(); } catch { /* egal */ }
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

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled)
        {
            Focus();
            OpenMenu();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode is Keys.Space or Keys.Enter || (e.Alt && e.KeyCode == Keys.Down))
        {
            OpenMenu();
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Down && !e.Alt)
        {
            if (_items.Count > 0) SelectedIndex = (_selectedIndex + 1 + _items.Count) % _items.Count;
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Up)
        {
            if (_items.Count > 0) SelectedIndex = (_selectedIndex - 1 + _items.Count) % _items.Count;
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.F4)
        {
            OpenMenu();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Escape && _open)
        {
            CloseMenu();
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!Enabled || _items.Count == 0) return;
        int dir = Math.Sign(e.Delta);
        SelectedIndex = Math.Clamp(_selectedIndex + dir, 0, _items.Count - 1);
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
        if (!Enabled) CloseMenu();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _menu?.Dispose();
            _menu = null;
        }
        base.Dispose(disposing);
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

        Color fill = !Enabled ? Theme.Blend(Theme.Input, BackColor, 0.35f) : (_open ? Theme.CardAlt : Theme.Input);
        Color border = !Enabled ? Theme.BorderSoft : (_open || Focused ? Theme.Alpha(Theme.Accent, 170) : (_hover ? Theme.Border : Theme.Border));
        Color textColor = !Enabled ? Theme.TextDim : Theme.Text;

        var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
        float radius = Theme.S(this, 8);
        Theme.FillRound(g, fill, rect, radius);
        Theme.DrawRound(g, border, 1f, rect, radius);

        int padL = Theme.S(this, 10);
        int padR = Theme.S(this, 27);
        var textRect = new Rectangle(padL, 0, Math.Max(0, Width - padL - padR), Height);
        string label = SelectedItem ?? string.Empty;
        TextRenderer.DrawText(g, label, Font, textRect, textColor, Theme.LeftCenter);

        float iconSize = Math.Min(Theme.S(this, 13), Height - Theme.S(this, 8));
        var ir = new RectangleF(Width - padR + Theme.S(this, 4), (Height - iconSize) / 2f, iconSize, iconSize);
        Theme.DrawIcon(g, AppIcon.ChevronDown, ir, !Enabled ? Theme.TextDim : (_open ? Theme.Accent : Theme.TextMuted));

        if (Focused && ShowFocusCues && Enabled)
        {
            var fr = new RectangleF(2f, 2f, Width - 4f, Height - 4f);
            Theme.DrawRound(g, Theme.Alpha(Theme.Accent, 150), 1.2f, fr, Math.Max(0, radius - 1));
        }
    }
}
