using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

internal sealed class SettingsCard : RoundedPanel
{
    private static readonly (int Seconds, string Label)[] LengthPresets =
    [
        (30, "0:30 Min"),
        (60, "1 Min"),
        (120, "2 Min"),
        (180, "3 Min"),
        (300, "5 Min"),
        (600, "10 Min"),
        (900, "15 Min"),
        (1200, "20 Min"),
        (1800, "30 Min"),
        (2700, "45 Min"),
        (3600, "1 Stunde"),
        (5400, "1,5 Stunden"),
        (7200, "2 Stunden")
    ];

    private readonly DropdownBox _lengthDropdown;
    private readonly FlatButton _changeDirButton;
    private readonly FlatButton _openDirButton;
    private readonly ToggleSwitch _mkvToggle;
    private readonly ToggleSwitch _stemsToggle;
    private readonly ToolTip _tips;

    private readonly List<int> _lengthSeconds = [];
    private string _outputPath = string.Empty;
    private bool _ffmpegAvailable = true;
    private bool _locked;
    private bool _initializing;

    public event EventHandler? ClipLengthChanged;
    public event EventHandler? ChangeOutputDirRequested;
    public event EventHandler? OpenOutputDirRequested;
    public event EventHandler? OptionsChanged;

    public int SelectedClipSeconds
    {
        get
        {
            int idx = _lengthDropdown.SelectedIndex;
            return idx >= 0 && idx < _lengthSeconds.Count ? _lengthSeconds[idx] : 300;
        }
    }

    public bool MkvEnabled => _mkvToggle.Checked && _ffmpegAvailable;
    public bool StemsEnabled => _stemsToggle.Checked;

    public SettingsCard()
    {
        FillColor = Theme.Card;
        BorderColor = Theme.Border;
        Radius = 15;
        Height = Theme.S(this, 160);

        _lengthDropdown = new DropdownBox { BackColor = Theme.Card };
        Controls.Add(_lengthDropdown);

        _changeDirButton = new FlatButton
        {
            Style = ButtonStyle.Ghost,
            Icon = AppIcon.Folder,
            IconSize = 15,
            Radius = 7,
            BackColor = Theme.Card
        };
        Controls.Add(_changeDirButton);

        _openDirButton = new FlatButton
        {
            Style = ButtonStyle.Ghost,
            Icon = AppIcon.External,
            IconSize = 14,
            Radius = 7,
            BackColor = Theme.Card
        };
        Controls.Add(_openDirButton);

        _mkvToggle = new ToggleSwitch { BackColor = Theme.Card };
        Controls.Add(_mkvToggle);

        _stemsToggle = new ToggleSwitch { BackColor = Theme.Card };
        Controls.Add(_stemsToggle);

        _tips = new ToolTip { AutoPopDelay = 8000, InitialDelay = 350, ReshowDelay = 150, ShowAlways = true };
        _tips.SetToolTip(_lengthDropdown, "Wie viele Minuten der Daueraufnahme bei F9 gespeichert werden (Rollpuffer)");
        _tips.SetToolTip(_changeDirButton, "Speicherort ändern");
        _tips.SetToolTip(_openDirButton, "Speicherort im Explorer öffnen");
        _tips.SetToolTip(_mkvToggle, "Eine Datei mit 4 Audiospuren (Mix, Mikrofon, Discord, PC-Audio) als verlustfreies FLAC-MKV");
        _tips.SetToolTip(_stemsToggle, "Zusätzlich die 3 Einzelspuren als WAV-Dateien im Unterordner „spuren“ speichern");

        _lengthDropdown.SelectedIndexChanged += (_, _) =>
        {
            Invalidate();
            if (!_initializing) ClipLengthChanged?.Invoke(this, EventArgs.Empty);
        };
        _changeDirButton.Click += (_, _) => ChangeOutputDirRequested?.Invoke(this, EventArgs.Empty);
        _openDirButton.Click += (_, _) => OpenOutputDirRequested?.Invoke(this, EventArgs.Empty);
        _mkvToggle.CheckedChanged += (_, _) =>
        {
            Invalidate();
            if (!_initializing) OptionsChanged?.Invoke(this, EventArgs.Empty);
        };
        _stemsToggle.CheckedChanged += (_, _) =>
        {
            Invalidate();
            if (!_initializing) OptionsChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public void InitializeOptions(int clipSeconds, bool mkv, bool stems, bool ffmpegAvailable, string outputPath)
    {
        _initializing = true;
        _lengthSeconds.Clear();
        var labels = new List<string>();
        foreach (var p in LengthPresets)
        {
            _lengthSeconds.Add(p.Seconds);
            labels.Add(p.Label);
        }

        int selected = _lengthSeconds.IndexOf(clipSeconds);
        if (selected < 0)
        {
            _lengthSeconds.Add(clipSeconds);
            labels.Add(FormatCustomLength(clipSeconds));
            selected = _lengthSeconds.Count - 1;
        }

        _lengthDropdown.SetItems(labels, selected, raiseEvent: false);
        _ffmpegAvailable = ffmpegAvailable;
        _mkvToggle.SetCheckedSilent(mkv && ffmpegAvailable);
        _stemsToggle.SetCheckedSilent(stems);
        _outputPath = outputPath;

        _mkvToggle.Enabled = _ffmpegAvailable && !_locked;
        _stemsToggle.Enabled = !_locked;
        _initializing = false;
        Invalidate();
    }

    public void SetOutputDirectory(string path)
    {
        _outputPath = path;
        Invalidate();
    }

    public void SetFfmpegAvailable(bool available)
    {
        _ffmpegAvailable = available;
        if (!available)
        {
            _initializing = true;
            _mkvToggle.SetCheckedSilent(false);
            _initializing = false;
        }
        _mkvToggle.Enabled = available && !_locked;
        Invalidate();
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        _lengthDropdown.Enabled = !locked;
        _changeDirButton.Enabled = !locked;
        _openDirButton.Enabled = true;
        _mkvToggle.Enabled = !locked && _ffmpegAvailable;
        _stemsToggle.Enabled = !locked;
        Invalidate();
    }

    private static string FormatCustomLength(int seconds)
    {
        int m = seconds / 60;
        int s = seconds % 60;
        if (m >= 60)
        {
            return $"{m / 60}:{m % 60:00}:{s:00} Std";
        }
        return $"{m}:{s:00} Min";
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_lengthDropdown is null || _changeDirButton is null || _openDirButton is null || _mkvToggle is null || _stemsToggle is null) return;
        int pad = Theme.S(this, 14);
        _lengthDropdown.Bounds = new Rectangle(Width - pad - Theme.S(this, 156), Theme.S(this, 32), Theme.S(this, 156), Theme.S(this, 27));
        _openDirButton.Bounds = new Rectangle(Width - pad - Theme.S(this, 26), Theme.S(this, 67), Theme.S(this, 26), Theme.S(this, 26));
        _changeDirButton.Bounds = new Rectangle(Width - pad - Theme.S(this, 57), Theme.S(this, 67), Theme.S(this, 26), Theme.S(this, 26));
        _mkvToggle.Location = new Point(pad, Theme.S(this, 103));
        _stemsToggle.Location = new Point(Width - pad - Theme.S(this, 168), Theme.S(this, 103));
    }

    private void ToggleFromLabelClick(Point location)
    {
        int pad = Theme.S(this, 14);
        int rowTop = Theme.S(this, 100);
        int rowH = Theme.S(this, 26);
        var mkvLabel = new Rectangle(pad + Theme.S(this, 43), rowTop, Theme.S(this, 130), rowH);
        var stemsLabel = new Rectangle(Width - pad - Theme.S(this, 168) + Theme.S(this, 43), rowTop, Theme.S(this, 130), rowH);
        if (mkvLabel.Contains(location) && _mkvToggle.Enabled)
        {
            _mkvToggle.Checked = !_mkvToggle.Checked;
        }
        else if (stemsLabel.Contains(location) && _stemsToggle.Enabled)
        {
            _stemsToggle.Checked = !_stemsToggle.Checked;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) ToggleFromLabelClick(e.Location);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 14);

        // Kopfzeile
        var headerRect = new Rectangle(pad, Theme.S(this, 10), Width - pad * 2, Theme.S(this, 16));
        TextRenderer.DrawText(g, "CLIP & AUSGABE", Theme.FontSection, headerRect, Theme.TextMuted, Theme.LeftCenter);

        // Clip-Länge
        var lenLabel = new Rectangle(pad, Theme.S(this, 32), Theme.S(this, 100), Theme.S(this, 27));
        TextRenderer.DrawText(g, "Clip-Länge (F9)", Theme.FontBase, lenLabel, Theme.Text, Theme.LeftCenter);

        // Speicherort
        var dirLabel = new Rectangle(pad, Theme.S(this, 67), Theme.S(this, 88), Theme.S(this, 26));
        TextRenderer.DrawText(g, "Speicherort", Theme.FontBase, dirLabel, Theme.Text, Theme.LeftCenter);

        int pathLeft = pad + Theme.S(this, 91);
        int pathRight = Width - pad - Theme.S(this, 62);
        var pathRect = new Rectangle(pathLeft, Theme.S(this, 67), Math.Max(10, pathRight - pathLeft), Theme.S(this, 26));
        TextRenderer.DrawText(g, string.IsNullOrEmpty(_outputPath) ? "–" : _outputPath, Theme.FontSmall, pathRect, _outputColor(), Theme.LeftCenter);

        // Ausgabe-Optionen
        bool mkvLabelEnabled = _ffmpegAvailable && !_locked;
        bool stemsLabelEnabled = !_locked;
        int labelTop = Theme.S(this, 100);
        int labelH = Theme.S(this, 26);

        var mkvLabelRect = new Rectangle(pad + Theme.S(this, 43), labelTop, Theme.S(this, 120), labelH);
        TextRenderer.DrawText(g, "Mehrspur-MKV", Theme.FontSmall, mkvLabelRect, mkvLabelEnabled ? Theme.Text : Theme.TextDim, Theme.LeftCenter);

        int stemsX = Width - pad - Theme.S(this, 168) + Theme.S(this, 43);
        var stemsLabelRect = new Rectangle(stemsX, labelTop, Theme.S(this, 125), labelH);
        TextRenderer.DrawText(g, "Einzelspuren (WAV)", Theme.FontSmall, stemsLabelRect, stemsLabelEnabled ? Theme.Text : Theme.TextDim, Theme.LeftCenter);

        // Zusammenfassung
        string summary;
        Color summaryColor;
        if (!_ffmpegAvailable)
        {
            summary = "FFmpeg fehlt: Mix-WAV + 3 WAV-Spuren werden automatisch gespeichert";
            summaryColor = Theme.Amber;
        }
        else if (MkvEnabled && StemsEnabled)
        {
            summary = "Pro Clip: Mix-WAV + Mehrspur-MKV + 3 WAV-Spuren";
            summaryColor = Theme.TextMuted;
        }
        else if (MkvEnabled)
        {
            summary = "Pro Clip: Mix-WAV + Mehrspur-MKV (4 Spuren)";
            summaryColor = Theme.TextMuted;
        }
        else
        {
            summary = "Pro Clip: Mix-WAV + 3 WAV-Spuren (ohne MKV)";
            summaryColor = Theme.TextMuted;
        }

        var sumRect = new Rectangle(pad, Theme.S(this, 133), Width - pad * 2, Theme.S(this, 17));
        TextRenderer.DrawText(g, summary, Theme.FontTiny, sumRect, summaryColor, Theme.LeftCenter);
    }

    private Color _outputColor() => _locked ? Theme.TextDim : Theme.TextMuted;
}
