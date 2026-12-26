using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal sealed class CloudQueueRow
{
    public string Title { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public double Progress { get; init; } = -1; // 0..1 = show progress bar; <0 = no bar
    public Color Color { get; init; } = Theme.Accent;
}

/// <summary>Dark cloud status dashboard inside Settings → ClipStudio Cloud: headline, per-upload rows with progress bars, footer.</summary>
internal sealed class CloudQueueView : Control
{
    private string _headline = string.Empty, _sub = string.Empty, _extra = string.Empty, _footer = string.Empty;
    private Color _headlineColor = Theme.TextMuted;
    private readonly List<CloudQueueRow> _rows = [];

    public CloudQueueView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        TabStop = false;
    }

    public void SetContent(string headline, Color headlineColor, string? sub, IEnumerable<CloudQueueRow> rows, string? extra, string footer)
    {
        _headline = headline;
        _headlineColor = headlineColor;
        _sub = sub ?? string.Empty;
        _rows.Clear();
        _rows.AddRange(rows);
        _extra = extra ?? string.Empty;
        _footer = footer ?? string.Empty;
        Invalidate();
    }

    private const TextFormatFlags Line = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
    private const TextFormatFlags RightFmt = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int y = Theme.S(this, 2);
        int w = Width;
        TextRenderer.DrawText(g, _headline, Theme.FontSmall, new Rectangle(0, y, w, Theme.S(this, 18)), _headlineColor, Line);
        y += Theme.S(this, 20);
        if (_sub.Length > 0)
        {
            TextRenderer.DrawText(g, _sub, Theme.FontTiny, new Rectangle(0, y, w, Theme.S(this, 15)), Theme.TextDim, Line);
            y += Theme.S(this, 16);
        }
        int maxRows = 2;
        foreach (var row in _rows.Take(maxRows))
        {
            var stateSize = TextRenderer.MeasureText(row.State, Theme.FontTiny, new Size(400, 40), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            int stateW = Math.Min(w / 2, stateSize.Width + Theme.S(this, 4));
            TextRenderer.DrawText(g, row.Title, Theme.FontTiny, new Rectangle(0, y, Math.Max(10, w - stateW - Theme.S(this, 6)), Theme.S(this, 15)), Theme.Text, Line);
            TextRenderer.DrawText(g, row.State, Theme.FontTiny, new Rectangle(w - stateW, y, stateW, Theme.S(this, 15)), row.Color, RightFmt);
            y += Theme.S(this, 16);
            if (row.Progress >= 0)
            {
                int barH = Theme.S(this, 5);
                var bg = new RectangleF(0, y, w, barH);
                Theme.FillRound(g, Theme.Input, bg, barH / 2f);
                float fillW = (float)(w * Math.Clamp(row.Progress, 0, 1));
                if (fillW > 0.5f)
                    Theme.FillRound(g, row.Color, new RectangleF(0, y, Math.Max(barH, fillW), barH), barH / 2f);
                y += Theme.S(this, 11);
            }
            else
            {
                y += Theme.S(this, 4);
            }
        }
        if (_extra.Length > 0 && y + Theme.S(this, 14) <= Height - Theme.S(this, 15))
        {
            TextRenderer.DrawText(g, _extra, Theme.FontTiny, new Rectangle(0, y, w, Theme.S(this, 14)), Theme.TextDim, Line);
            y += Theme.S(this, 14);
        }
        if (_footer.Length > 0)
        {
            int fy = Math.Max(y, Height - Theme.S(this, 16));
            TextRenderer.DrawText(g, _footer, Theme.FontTiny, new Rectangle(0, fy, w, Theme.S(this, 16)), Theme.TextDim, Line);
        }
    }
}
