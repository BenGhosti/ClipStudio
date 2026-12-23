using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

internal sealed class ClipRow : RoundedPanel
{
    private readonly ClipResult _result;
    private readonly FlatButton _playButton;
    private readonly FlatButton _folderButton;
    private readonly ToolTip _tips;
    private readonly Color _badgeColor;

    public event EventHandler? PlayRequested;
    public event EventHandler? OpenFolderRequested;

    public ClipRow(ClipResult result)
    {
        _result = result;
        bool hasWarning = !string.IsNullOrWhiteSpace(result.Warning);
        _badgeColor = hasWarning ? Theme.Amber : Theme.Accent;

        FillColor = Theme.Card;
        BorderColor = Theme.BorderSoft;
        Radius = 13;
        Height = Theme.S(this, 52);
        Margin = new Padding(0, 0, 0, Theme.S(this, 6));
        BackColor = Theme.Bg;

        _playButton = new FlatButton
        {
            Style = ButtonStyle.Dark,
            Icon = AppIcon.Play,
            Text = "Abspielen",
            IconSize = 12,
            Radius = 9,
            BackColor = Theme.Card,
            Font = Theme.FontButtonSmall,
            Enabled = !string.IsNullOrWhiteSpace(result.MixWavPath) && File.Exists(result.MixWavPath)
        };
        _playButton.Click += (_, _) => PlayRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(_playButton);

        _folderButton = new FlatButton
        {
            Style = ButtonStyle.Ghost,
            Icon = AppIcon.Folder,
            IconSize = 15,
            Radius = 9,
            BackColor = Theme.Card
        };
        _folderButton.Click += (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(_folderButton);

        _tips = new ToolTip { AutoPopDelay = 10000, InitialDelay = 400, ShowAlways = true };
        string tipText = $"{UiFormat.ClipTitle(result.StartedAt)}\n{UiFormat.ClipMeta(result)}\n{result.FolderPath}";
        if (!string.IsNullOrWhiteSpace(result.Warning)) tipText += "\nHinweis: " + result.Warning;
        _tips.SetToolTip(this, tipText);
        _tips.SetToolTip(_playButton, "Mix-WAV abspielen");
        _tips.SetToolTip(_folderButton, "Clip-Ordner im Explorer öffnen");
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_playButton is null || _folderButton is null) return;
        int pad = Theme.S(this, 12);
        int h = Theme.S(this, 28);
        int folderW = Theme.S(this, 30);
        int playW = Theme.S(this, 92);
        int y = (Height - h) / 2;
        _folderButton.Bounds = new Rectangle(Width - pad - folderW, y, folderW, h);
        _playButton.Bounds = new Rectangle(_folderButton.Left - Theme.S(this, 6) - playW, y, playW, h);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        ApplyHover(true);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        // Nur zurücksetzen, wenn die Maus die Zeile wirklich verlassen hat (nicht in ein Kind-Control).
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position)))
        {
            ApplyHover(false);
        }
    }

    private void ApplyHover(bool hover)
    {
        Color fill = hover ? Theme.CardAlt : Theme.Card;
        Color border = hover ? Theme.Border : Theme.BorderSoft;
        if (FillColor == fill && BorderColor == border) return;
        FillColor = fill;
        BorderColor = border;
        _playButton.BackColor = fill;
        _folderButton.BackColor = fill;
        _playButton.Invalidate();
        _folderButton.Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left) OpenFolderRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 12);

        var badge = new RectangleF(pad, (Height - Theme.S(this, 28)) / 2f, Theme.S(this, 28), Theme.S(this, 28));
        Theme.FillRound(g, Theme.Alpha(_badgeColor, 28), badge, Theme.S(this, 9));
        Theme.DrawRound(g, Theme.Alpha(_badgeColor, 64), 1f, badge, Theme.S(this, 9));
        var iconRect = new RectangleF(badge.X + Theme.S(this, 7), badge.Y + Theme.S(this, 7), Theme.S(this, 14), Theme.S(this, 14));
        Theme.DrawIcon(g, AppIcon.Waveform, iconRect, _badgeColor);

        int textLeft = pad + Theme.S(this, 28) + Theme.S(this, 10);
        int textRight = _playButton.Left - Theme.S(this, 10);
        int textW = Math.Max(10, textRight - textLeft);

        var titleRect = new Rectangle(textLeft, Theme.S(this, 7), textW, Theme.S(this, 20));
        TextRenderer.DrawText(g, UiFormat.ClipTitle(_result.StartedAt), Theme.FontButton, titleRect, Theme.Text, Theme.LeftCenter);

        bool hasWarning = !string.IsNullOrWhiteSpace(_result.Warning);
        var metaRect = new Rectangle(textLeft, Theme.S(this, 26), textW, Theme.S(this, 17));
        Color metaColor = hasWarning ? Theme.Amber : Theme.TextMuted;
        TextRenderer.DrawText(g, UiFormat.ClipMeta(_result), Theme.FontTiny, metaRect, metaColor, Theme.LeftCenter);
    }
}

internal sealed class ClipListPanel : Panel
{
    private readonly FlowLayoutPanel _flow;
    private readonly List<ClipRow> _rows = [];

    public event Action<ClipResult>? PlayRequested;
    public event Action<ClipResult>? OpenFolderRequested;

    public int ClipCount => _rows.Count;

    public ClipListPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.Bg,
            Padding = new Padding(0, 0, Theme.S(this, 2), 0),
            Margin = Padding.Empty,
            TabStop = false
        };
        _flow.Resize += (_, _) => AdjustRowWidths();
        Controls.Add(_flow);
    }

    public void SetClips(IEnumerable<ClipResult> clips)
    {
        _flow.SuspendLayout();
        foreach (var row in _rows)
        {
            row.Dispose();
        }
        _rows.Clear();
        _flow.Controls.Clear();

        foreach (var clip in clips)
        {
            var row = new ClipRow(clip);
            var captured = clip;
            row.PlayRequested += (_, _) => PlayRequested?.Invoke(captured);
            row.OpenFolderRequested += (_, _) => OpenFolderRequested?.Invoke(captured);
            _rows.Add(row);
            _flow.Controls.Add(row);
        }

        bool hasClips = _rows.Count > 0;
        _flow.Visible = hasClips;
        _flow.ResumeLayout(true);
        AdjustRowWidths();
        _flow.AutoScrollPosition = Point.Empty;
        Invalidate();
    }

    private void AdjustRowWidths()
    {
        int width = _flow.ClientSize.Width - Theme.S(this, 8);
        if (width < Theme.S(this, 120)) return;
        foreach (var row in _rows)
        {
            if (row.Width != width) row.Width = width;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_rows.Count > 0) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(1.5f, 1.5f, Width - 3f, Height - 3f);
        float radius = Theme.S(this, 15);
        using (var path = Theme.RoundRect(rect, radius))
        using (var pen = new Pen(Theme.BorderSoft, 1.3f) { DashStyle = DashStyle.Dash, DashPattern = [5f, 4f] })
        {
            g.DrawPath(pen, path);
        }

        float cy = Height / 2f;
        int badge = Theme.S(this, 44);
        var badgeRect = new RectangleF((Width - badge) / 2f, cy - Theme.S(this, 46), badge, badge);
        Theme.FillRound(g, Theme.Card, badgeRect, Theme.S(this, 14));
        Theme.DrawRound(g, Theme.Border, 1f, badgeRect, Theme.S(this, 14));
        var iconRect = new RectangleF(badgeRect.X + Theme.S(this, 12), badgeRect.Y + Theme.S(this, 12), Theme.S(this, 20), Theme.S(this, 20));
        Theme.DrawIcon(g, AppIcon.Waveform, iconRect, Theme.Accent);

        var titleRect = new Rectangle(0, (int)(cy - Theme.S(this, 2)), Width, Theme.S(this, 24));
        TextRenderer.DrawText(g, "Noch keine Clips", Theme.FontTitle, titleRect, Theme.TextMuted, Theme.CenterCenter);

        var subRect = new Rectangle(Theme.S(this, 24), (int)(cy + Theme.S(this, 22)), Width - Theme.S(this, 48), Theme.S(this, 34));
        TextRenderer.DrawText(g, "Starte die Daueraufnahme – mit F9 speicherst du die letzten Minuten als Clip. Die Aufnahme läuft dabei durchgehend weiter.", Theme.FontSmall, subRect, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }
}
