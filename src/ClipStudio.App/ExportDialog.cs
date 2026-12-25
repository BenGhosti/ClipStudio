using System.Diagnostics;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Bibliothek: Clip mit neu gemischten Audiospuren als MP4 oder MKV exportieren.</summary>
internal sealed class ExportDialog : Form
{
    private sealed class ExportTrackRow : Control
    {
        private readonly ToggleSwitch _toggle;
        private readonly GainSlider _slider;
        public int StreamIndex { get; }
        public string TrackTitle { get; }
        public bool IsEnabled => _toggle.Checked;
        public double Gain => _slider.Value / 100.0;

        public ExportTrackRow(int streamIndex, string title, bool enabled = true, int gain = 100)
        {
            StreamIndex = streamIndex;
            TrackTitle = title;
            Height = Theme.S(this, 38);
            BackColor = Theme.Card;
            _toggle = new ToggleSwitch { BackColor = Theme.Card, Checked = enabled };
            _slider = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Accent, Minimum = 0, Maximum = 200 };
            _slider.SetValueSilent(gain);
            _toggle.CheckedChanged += (_, _) => { _slider.Enabled = _toggle.Checked; Invalidate(); };
            _slider.Enabled = enabled;
            _slider.ValueChanged += (_, _) => Invalidate();
            Controls.Add(_toggle);
            Controls.Add(_slider);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            // Height wird im Konstruktor gesetzt, bevor die Controls existieren → Layout ohne Kinder abfangen.
            if (_toggle is null || _slider is null) return;
            int pad = Theme.S(this, 8);
            _toggle.Location = new Point(Theme.S(this, 28), (Height - _toggle.Height) / 2);
            _slider.Bounds = new Rectangle(Theme.S(this, 242), (Height - Theme.S(this, 22)) / 2, Math.Max(80, Width - Theme.S(this, 242) - Theme.S(this, 64)), Theme.S(this, 22));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var col = _toggle.Checked ? Theme.Text : Theme.TextDim;
            TextRenderer.DrawText(g, TrackTitle, Theme.FontLabel, new Rectangle(Theme.S(this, 68), 0, Theme.S(this, 170), Height), col, Theme.LeftCenter);
            TextRenderer.DrawText(g, _slider.Value + " %", Theme.FontSmall, new Rectangle(Width - Theme.S(this, 58), 0, Theme.S(this, 54), Height), col, Theme.RightCenter);
        }
    }

    private readonly MainForm _host;
    private readonly LibraryClip _clip;
    private readonly List<ExportTrackRow> _rows = [];
    private readonly DropdownBox _formatBox;
    private readonly DropdownBox _videoBox;
    private readonly ToggleSwitch _allVideoToggle;
    private readonly TextBox _folderBox;
    private readonly FlatButton _changeFolderButton;
    private readonly FlatButton _exportButton;
    private readonly FlatButton _openFolderButton;
    private readonly FlatButton _closeButton;
    private readonly Label _statusLabel;
    private string? _lastExportPath;

    public ExportDialog(MainForm host, LibraryClip clip)
    {
        _host = host;
        _clip = clip;
        AutoScaleMode = AutoScaleMode.None;
        Text = "Export clip – " + clip.Title;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(Theme.S(this, 660), Theme.S(this, 560));
        try { Icon = host.Icon; } catch { /* egal */ }

        var titleLabel = new Label
        {
            Text = clip.Title, Font = new Font(Theme.FontFamilySemibold, 14f, FontStyle.Regular, GraphicsUnit.Point),
            ForeColor = Theme.Text, BackColor = Theme.Bg, AutoEllipsis = true,
            Bounds = new Rectangle(Theme.S(this, 20), Theme.S(this, 14), Theme.S(this, 620), Theme.S(this, 26))
        };
        Controls.Add(titleLabel);
        var metaLabel = new Label
        {
            Text = UiFormat.ClipMeta(clip) + "  ·  " + UiFormat.ClipTitle(clip.RecordedAtLocal),
            Font = Theme.FontSmall, ForeColor = Theme.TextMuted, BackColor = Theme.Bg, AutoEllipsis = true,
            Bounds = new Rectangle(Theme.S(this, 20), Theme.S(this, 40), Theme.S(this, 620), Theme.S(this, 18))
        };
        Controls.Add(metaLabel);

        var mixCard = new RoundedPanel
        {
            Bounds = new Rectangle(Theme.S(this, 20), Theme.S(this, 68), Theme.S(this, 620), Theme.S(this, 208)),
            FillColor = Theme.Card, BorderColor = Theme.Border, Radius = 14
        };
        Controls.Add(mixCard);

        var titles = clip.GetAudioTitleList();
        bool hasStems = titles.Any(t => t.Equals("Microphone", StringComparison.OrdinalIgnoreCase) || t.Equals("Mikrofon", StringComparison.OrdinalIgnoreCase) || t.Equals("Discord", StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < titles.Length; i++)
        {
            if (hasStems && titles[i].Equals("Mix", StringComparison.OrdinalIgnoreCase)) continue;
            _rows.Add(new ExportTrackRow(i, titles[i]));
        }
        if (_rows.Count == 0) _rows.Add(new ExportTrackRow(0, "Audio"));
        int y = Theme.S(this, 34);
        foreach (var row in _rows)
        {
            row.Bounds = new Rectangle(Theme.S(this, 10), y, mixCard.Width - Theme.S(this, 20), Theme.S(this, 36));
            mixCard.Controls.Add(row);
            y += Theme.S(this, 38);
        }

        int formY = Theme.S(this, 288);
        var exportCard = new RoundedPanel
        {
            Bounds = new Rectangle(Theme.S(this, 20), formY, Theme.S(this, 620), Theme.S(this, 170)),
            FillColor = Theme.Card, BorderColor = Theme.Border, Radius = 14
        };
        Controls.Add(exportCard);

        var fmtLabel = new Label { Text = "Format", Font = Theme.FontSmall, ForeColor = Theme.TextMuted, BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 34), Theme.S(this, 62), Theme.S(this, 26)), TextAlign = ContentAlignment.MiddleLeft };
        exportCard.Controls.Add(fmtLabel);
        _formatBox = new DropdownBox { BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 80), Theme.S(this, 34), Theme.S(this, 350), Theme.S(this, 27)) };
        _formatBox.SetItems(["MP4 (video copy + AAC, compatible)", "MKV (video copy + Opus)"], 0);
        exportCard.Controls.Add(_formatBox);

        var vidLabel = new Label { Text = "Video", Font = Theme.FontSmall, ForeColor = Theme.TextMuted, BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 68), Theme.S(this, 62), Theme.S(this, 26)), TextAlign = ContentAlignment.MiddleLeft };
        exportCard.Controls.Add(vidLabel);
        _videoBox = new DropdownBox { BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 80), Theme.S(this, 68), Theme.S(this, 210), Theme.S(this, 27)) };
        var vTitles = clip.GetVideoTitleList();
        _videoBox.SetItems(vTitles.Length > 0 ? vTitles : ["Video"], 0);
        _videoBox.Enabled = clip.VideoTracks > 1;
        exportCard.Controls.Add(_videoBox);
        _allVideoToggle = new ToggleSwitch { BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 302), Theme.S(this, 72), Theme.S(this, 36), Theme.S(this, 20)), Enabled = clip.VideoTracks > 1 };
        exportCard.Controls.Add(_allVideoToggle);
        var allLabel = new Label { Text = "All video tracks (MKV only)", Font = Theme.FontSmall, ForeColor = Theme.Text, BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 344), Theme.S(this, 66), Theme.S(this, 240), Theme.S(this, 27)), TextAlign = ContentAlignment.MiddleLeft };
        exportCard.Controls.Add(allLabel);

        var folderLabel = new Label { Text = "Destination", Font = Theme.FontSmall, ForeColor = Theme.TextMuted, BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 104), Theme.S(this, 62), Theme.S(this, 28)), TextAlign = ContentAlignment.MiddleLeft };
        exportCard.Controls.Add(folderLabel);
        _folderBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall,
            Bounds = new Rectangle(Theme.S(this, 80), Theme.S(this, 104), Theme.S(this, 430), Theme.S(this, 27)),
            Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        exportCard.Controls.Add(_folderBox);
        _changeFolderButton = new FlatButton { Text = "Change…", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Bounds = new Rectangle(Theme.S(this, 518), Theme.S(this, 104), Theme.S(this, 86), Theme.S(this, 27)) };
        _changeFolderButton.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Choose destination folder for export", UseDescriptionForTitle = true, SelectedPath = Directory.Exists(_folderBox.Text) ? _folderBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            if (dlg.ShowDialog(this) == DialogResult.OK) _folderBox.Text = dlg.SelectedPath;
        };
        exportCard.Controls.Add(_changeFolderButton);

        // Layout-Höhe exportCard anpassen (Buttons unten)
        exportCard.Height = Theme.S(this, 170);
        formY = exportCard.Top;
        _statusLabel = new Label
        {
            Text = "Video is copied without re-encoding; only the mix is recalculated.",
            Font = Theme.FontTiny, ForeColor = Theme.TextMuted, BackColor = Theme.Bg, AutoEllipsis = true,
            Bounds = new Rectangle(Theme.S(this, 22), Theme.S(this, 470), Theme.S(this, 616), Theme.S(this, 18))
        };
        Controls.Add(_statusLabel);

        _exportButton = new FlatButton { Text = "Export", Style = ButtonStyle.Primary, Icon = AppIcon.Save, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 424), Theme.S(this, 502), Theme.S(this, 140), Theme.S(this, 40)) };
        _exportButton.Click += async (_, _) => await DoExportAsync();
        Controls.Add(_exportButton);
        _openFolderButton = new FlatButton { Text = "Open folder", Style = ButtonStyle.Secondary, Icon = AppIcon.External, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButtonSmall, Bounds = new Rectangle(Theme.S(this, 290), Theme.S(this, 504), Theme.S(this, 124), Theme.S(this, 36)), Enabled = false };
        _openFolderButton.Click += (_, _) => OpenExportFolder();
        Controls.Add(_openFolderButton);
        _closeButton = new FlatButton { Text = "Close", Style = ButtonStyle.Ghost, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 574), Theme.S(this, 504), Theme.S(this, 66), Theme.S(this, 36)) };
        _closeButton.Click += (_, _) => Close();
        Controls.Add(_closeButton);

        _formatBox.SelectedIndexChanged += (_, _) => UpdateFormatDependent();
        UpdateFormatDependent();
    }

    private void UpdateFormatDependent()
    {
        bool mkv = _formatBox.SelectedIndex == 1;
        _allVideoToggle.Enabled = mkv && _clip.VideoTracks > 1;
        if (!mkv) _allVideoToggle.Checked = false;
        _videoBox.Enabled = _clip.VideoTracks > 1 && !_allVideoToggle.Checked;
    }

    private async Task DoExportAsync()
    {
        string folder = _folderBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            _statusLabel.Text = "Please choose a destination folder.";
            _statusLabel.ForeColor = Theme.Amber;
            return;
        }
        var tracks = _rows.Select(r => new ExportAudioTrack { StreamIndex = r.StreamIndex, Title = r.TrackTitle, Gain = r.Gain, Enabled = r.IsEnabled }).ToList();
        if (!tracks.Any(t => t.Enabled && t.Gain > 0.0001))
        {
            _statusLabel.Text = "At least one audio track must be enabled.";
            _statusLabel.ForeColor = Theme.Amber;
            return;
        }
        if (string.IsNullOrWhiteSpace(_host.FfmpegPath) || !File.Exists(_host.FfmpegPath))
        {
            _statusLabel.Text = "FFmpeg was not found.";
            _statusLabel.ForeColor = Theme.Red;
            return;
        }
        _exportButton.Enabled = false;
        _closeButton.Enabled = false;
        _statusLabel.ForeColor = Theme.Amber;
        _statusLabel.Text = "Exporting … (copying video, mixing audio)";
        try
        {
            var opts = new ExportOptions
            {
                OutputDirectory = folder,
                Format = _formatBox.SelectedIndex == 1 ? ExportFormat.Mkv : ExportFormat.Mp4,
                VideoTrackIndex = Math.Max(0, _videoBox.SelectedIndex),
                AllVideoTracks = _allVideoToggle.Checked,
                AudioTracks = tracks,
                AudioBitrateKbps = 192
            };
            string path = await ExportService.ExportAsync(_host.FfmpegPath, _clip.FilePath, _clip.Title, _clip.RecordedAtLocal, _clip.Id, opts);
            _lastExportPath = path;
            _openFolderButton.Enabled = true;
            _statusLabel.ForeColor = Theme.Green;
            _statusLabel.Text = $"Done: {Path.GetFileName(path)} ({UiFormat.FileSize(new FileInfo(path).Length)}) → {Path.GetDirectoryName(path)}";
        }
        catch (Exception ex)
        {
            Log.Error("Export failed", ex);
            _statusLabel.ForeColor = Theme.Red;
            _statusLabel.Text = "Export failed: " + ex.Message;
        }
        finally
        {
            _exportButton.Enabled = true;
            _closeButton.Enabled = true;
        }
    }

    private void OpenExportFolder()
    {
        try
        {
            if (!string.IsNullOrEmpty(_lastExportPath) && File.Exists(_lastExportPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExportPath}\"") { UseShellExecute = true });
            else if (Directory.Exists(_folderBox.Text))
                Process.Start(new ProcessStartInfo { FileName = _folderBox.Text, UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warn("Export folder could not be opened", ex); }
    }
}
