using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

/// <summary>Compact dark list of clips for the Storage Analyzer: title + size/date and "show in folder" / "recycle" icons.</summary>
internal sealed class AnalyzerList : Control
{
    private readonly List<LibraryClip> _items = [];
    private int _hoverIndex = -1, _hoverButton = -1; // 0 = folder, 1 = recycle
    private int _pressedIndex = -1, _pressedButton = -1;

    public event Action<LibraryClip>? RevealRequested;
    public event Action<LibraryClip>? DeleteRequested;

    public AnalyzerList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Card;
        TabStop = false;
    }

    public void SetItems(IEnumerable<LibraryClip> clips)
    {
        _items.Clear();
        _items.AddRange(clips);
        _hoverIndex = -1;
        _pressedIndex = -1;
        Invalidate();
    }

    private int RowHeight => Theme.S(this, 36);
    private int ButtonSize => Theme.S(this, 26);
    private Rectangle RowRect(int i) => new(Theme.S(this, 0), i * RowHeight, Width, RowHeight);
    private Rectangle ButtonRect(int i, int button)
    {
        int b = ButtonSize, gap = Theme.S(this, 4), pad = Theme.S(this, 8);
        int y = i * RowHeight + (RowHeight - b) / 2;
        int rx = Width - pad - b;
        int x = button == 0 ? rx - b - gap : rx; // 0 = folder, 1 = recycle
        return new Rectangle(x, y, b, b);
    }

    private (int Index, int Button) HitTest(Point p)
    {
        if (RowHeight <= 0) return (-1, -1);
        int idx = p.Y / RowHeight;
        if (idx < 0 || idx >= _items.Count) return (-1, -1);
        for (int b = 0; b < 2; b++)
            if (ButtonRect(idx, b).Contains(p)) return (idx, b);
        return (idx, -1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_items.Count == 0)
        {
            TextRenderer.DrawText(g, "No clips found.", Theme.FontSmall, new Rectangle(Theme.S(this, 10), 0, Width - Theme.S(this, 20), Height), Theme.TextDim, Theme.LeftCenter);
            return;
        }
        int tx = Theme.S(this, 10), tw = Math.Max(40, Width - Theme.S(this, 10) - ButtonSize * 2 - Theme.S(this, 28));
        using var rowBrush = new SolidBrush(Theme.CardAlt);
        for (int i = 0; i < _items.Count && i * RowHeight < Height; i++)
        {
            var clip = _items[i];
            var rr = RowRect(i);
            if (i == _hoverIndex || i == _pressedIndex)
            {
                using var path = Theme.RoundRect(new RectangleF(rr.X + 1, rr.Y + 1, rr.Width - 3, rr.Height - 2), Theme.S(this, 8));
                g.FillPath(rowBrush, path);
            }
            else if (i > 0)
            {
                using var pen = new Pen(Theme.Alpha(Theme.BorderSoft, 150), 1f);
                g.DrawLine(pen, tx, rr.Y, Width - Theme.S(this, 10), rr.Y);
            }
            string title = ClipTitles.DisplayTitle(clip);
            TextRenderer.DrawText(g, title, Theme.FontLabel, new Rectangle(tx, rr.Y + Theme.S(this, 2), tw, Theme.S(this, 18)), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            string meta = $"{UiFormat.FileSize(clip.SizeBytes)}  ·  {UiFormat.DurationShort(clip.DurationSeconds)}  ·  {UiFormat.ClipTitle(clip.RecordedAtLocal)}";
            TextRenderer.DrawText(g, meta, Theme.FontTiny, new Rectangle(tx, rr.Y + Theme.S(this, 19), tw, Theme.S(this, 14)), Theme.TextDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            for (int b = 0; b < 2; b++)
            {
                var br = ButtonRect(i, b);
                bool hot = i == _hoverIndex && _hoverButton == b;
                if (hot)
                {
                    using var bg = Theme.RoundRect(new RectangleF(br.X + 0.5f, br.Y + 0.5f, br.Width - 1, br.Height - 1), Theme.S(this, 7));
                    using var bfill = new SolidBrush(Theme.CardHover);
                    g.FillPath(bfill, bg);
                }
                Color col = b == 1 ? (hot ? Theme.Red : Theme.Alpha(Theme.Red, 190)) : (hot ? Theme.Text : Theme.TextDim);
                float ic = Theme.S(this, 13);
                Theme.DrawIcon(g, b == 0 ? AppIcon.Folder : AppIcon.Trash, new RectangleF(br.X + (br.Width - ic) / 2f, br.Y + (br.Height - ic) / 2f, ic, ic), col);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (idx, btn) = HitTest(e.Location);
        if (idx != _hoverIndex || btn != _hoverButton)
        {
            _hoverIndex = idx;
            _hoverButton = btn;
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex != -1 || _hoverButton != -1)
        {
            _hoverIndex = -1;
            _hoverButton = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0203) m.Msg = 0x0201;
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var (idx, btn) = HitTest(e.Location);
        _pressedIndex = idx;
        _pressedButton = btn;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var (idx, btn) = HitTest(e.Location);
        int pi = _pressedIndex, pb = _pressedButton;
        _pressedIndex = -1;
        _pressedButton = -1;
        if (idx >= 0 && idx == pi && btn == pb && btn >= 0 && idx < _items.Count)
        {
            if (btn == 0) RevealRequested?.Invoke(_items[idx]);
            else DeleteRequested?.Invoke(_items[idx]);
        }
        Invalidate();
    }
}
