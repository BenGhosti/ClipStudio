using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

/// <summary>Video an/aus + Monitorauswahl (mehrere Monitore = mehrere getrennte Videospuren in derselben MKV).</summary>
internal sealed class VideoSourceCard : RoundedPanel
{
    private readonly ToggleSwitch _master;
    private readonly List<(MonitorInfo Monitor, ToggleSwitch Toggle)> _rows = [];
    private readonly ToolTip _tips;
    private bool _loading;
    private bool _locked;

    public event EventHandler? Changed;

    public bool VideoEnabled => _master.Checked;

    public VideoSourceCard()
    {
        FillColor = Theme.Card;
        BorderColor = Theme.Border;
        Radius = 15;
        _master = new ToggleSwitch { BackColor = Theme.Card };
        _master.CheckedChanged += (_, _) =>
        {
            if (!_loading)
            {
                EnsureValidSelection();
                UpdateEnabledStates();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
        Controls.Add(_master);
        _tips = new ToolTip { AutoPopDelay = 8000, InitialDelay = 350, ShowAlways = true };
        _tips.SetToolTip(_master, "Videoaufnahme aktivieren/deaktivieren. Audio allein funktioniert immer.");
    }

    public void SetMonitors(IEnumerable<MonitorInfo> monitors, VideoSettings video)
    {
        foreach (var row in _rows) { Controls.Remove(row.Toggle); row.Toggle.Dispose(); }
        _rows.Clear();
        _loading = true;
        foreach (var m in monitors)
        {
            var t = new ToggleSwitch { BackColor = Theme.Card, Checked = video.MonitorIndices.Contains(m.Index) };
            int idx = m.Index;
            t.CheckedChanged += (_, _) => { if (!_loading) { UpdateEnabledStates(); Changed?.Invoke(this, EventArgs.Empty); } };
            _tips.SetToolTip(t, $"{m.Label}: {m.Width}×{m.Height} – eigene Videospur in der Master-MKV");
            _rows.Add((m, t));
            Controls.Add(t);
        }
        _master.SetCheckedSilent(video.Enabled);
        _loading = false;
        EnsureValidSelection();
        UpdateEnabledStates();
        Invalidate();
    }

    public void LoadFrom(VideoSettings video)
    {
        _loading = true;
        _master.SetCheckedSilent(video.Enabled);
        foreach (var r in _rows) r.Toggle.SetCheckedSilent(video.MonitorIndices.Contains(r.Monitor.Index));
        _loading = false;
        EnsureValidSelection();
        UpdateEnabledStates();
        Invalidate();
    }

    public void ApplyTo(VideoSettings video)
    {
        video.Enabled = _master.Checked;
        video.MonitorIndices = _rows.Where(r => r.Toggle.Checked).Select(r => r.Monitor.Index).OrderBy(i => i).ToList();
    }

    public List<MonitorInfo> GetSelectedMonitors() => _rows.Where(r => r.Toggle.Checked).Select(r => r.Monitor).ToList();

    private void EnsureValidSelection()
    {
        if (_rows.Count == 0) return;
        if (!_rows.Any(r => r.Toggle.Checked))
        {
            var primary = _rows.FirstOrDefault(r => r.Monitor.IsPrimary);
            _loading = true;
            (primary.Toggle ?? _rows[0].Toggle).SetCheckedSilent(true);
            _loading = false;
        }
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        UpdateEnabledStates();
    }

    private void UpdateEnabledStates()
    {
        _master.Enabled = !_locked && _rows.Count > 0;
        bool monitorsEnabled = !_locked && _master.Checked;
        foreach (var r in _rows) r.Toggle.Enabled = monitorsEnabled;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_master is null) return;
        int pad = Theme.S(this, 14);
        _master.Location = new Point(Width - pad - _master.Width, Theme.S(this, 13));
        int y = Theme.S(this, 52);
        int rowH = Theme.S(this, 27);
        foreach (var r in _rows)
        {
            r.Toggle.Location = new Point(pad + Theme.S(this, 2), y + (rowH - r.Toggle.Height) / 2);
            y += rowH;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 14);
        bool en = _master.Checked;

        var badge = new RectangleF(pad, Theme.S(this, 12), Theme.S(this, 28), Theme.S(this, 28));
        Color accent = en ? Theme.Accent : Theme.Blend(Theme.Accent, Theme.Card, 0.6f);
        Theme.FillRound(g, Theme.Alpha(accent, en ? 32 : 16), badge, Theme.S(this, 9));
        Theme.DrawRound(g, Theme.Alpha(accent, en ? 70 : 36), 1f, badge, Theme.S(this, 9));
        // kleines Video-Icon (Bildschirm)
        using (var pen = new Pen(accent, Theme.F(this, 1.6f)) { LineJoin = LineJoin.Round })
        {
            var r = new RectangleF(badge.X + Theme.S(this, 7), badge.Y + Theme.S(this, 8), Theme.S(this, 14), Theme.S(this, 10));
            Theme.DrawRound(g, accent, Theme.F(this, 1.5f), r, Theme.S(this, 3));
            g.DrawLine(pen, r.X + r.Width / 2, r.Bottom, r.X + r.Width / 2, r.Bottom + Theme.S(this, 3));
            g.DrawLine(pen, r.X + r.Width / 2 - Theme.S(this, 4), r.Bottom + Theme.S(this, 3), r.X + r.Width / 2 + Theme.S(this, 4), r.Bottom + Theme.S(this, 3));
        }

        var titleRect = new Rectangle(Theme.S(this, 52), Theme.S(this, 11), Width - Theme.S(this, 52) - pad - _master.Width - Theme.S(this, 6), Theme.S(this, 22));
        TextRenderer.DrawText(g, "Video & Monitore", Theme.FontTitle, titleRect, en ? Theme.Text : Theme.TextMuted, Theme.LeftCenter);
        var subRect = new Rectangle(Theme.S(this, 52), Theme.S(this, 31), Width - Theme.S(this, 52) - pad, Theme.S(this, 16));
        TextRenderer.DrawText(g, _rows.Count == 0 ? "Keine Monitore gefunden" : "Mehrere Monitore = getrennte Videospuren", Theme.FontTiny, subRect, Theme.TextMuted, Theme.LeftCenter);

        int y = Theme.S(this, 52);
        int rowH = Theme.S(this, 27);
        foreach (var r in _rows)
        {
            var label = $"{r.Monitor.Label}  ·  {r.Monitor.Width}×{r.Monitor.Height}";
            var col = !en || _locked ? Theme.TextDim : (r.Toggle.Checked ? Theme.Text : Theme.TextMuted);
            TextRenderer.DrawText(g, label, Theme.FontSmall, new Rectangle(pad + Theme.S(this, 44), y, Width - pad - Theme.S(this, 44), rowH), col, Theme.LeftCenter);
            y += rowH;
        }
    }
}
