using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// In-App-Viewer für einen Bibliotheks-Clip: Wiedergabe (Video + live gemischter Audio-Mix),
/// Spur-Mixer (an/aus, 0–200 %), Export als MP4/MKV, Umbenennen und Ordner öffnen.
/// </summary>
internal sealed class ClipViewerForm : Form
{
    private sealed class DrawCard : RoundedPanel
    {
        public Action<Graphics, DrawCard>? Painter;
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Painter?.Invoke(e.Graphics, this); }
    }

    private sealed class MixRow : Control
    {
        private readonly ToggleSwitch _toggle;
        private readonly GainSlider _slider;
        public int StreamIndex { get; }
        public string TrackTitle { get; }
        public bool IsEnabled => _toggle.Checked;
        public double Gain => _slider.Value / 100.0;
        public event EventHandler? Changed;

        public MixRow(int streamIndex, string title, int gainPercent = 100)
        {
            StreamIndex = streamIndex;
            TrackTitle = title;
            BackColor = Theme.Card;
            _toggle = new ToggleSwitch { BackColor = Theme.Card, Checked = true };
            _slider = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Blue, Minimum = 0, Maximum = 200 };
            if (title.StartsWith("Discord", StringComparison.OrdinalIgnoreCase)) _slider.AccentColor = Theme.Purple;
            else if (title.StartsWith("PC", StringComparison.OrdinalIgnoreCase)) _slider.AccentColor = Theme.Amber;
            else _slider.AccentColor = Theme.Blue;
            _slider.SetValueSilent(gainPercent);
            _toggle.CheckedChanged += (_, _) => { _slider.Enabled = _toggle.Checked; Invalidate(); Changed?.Invoke(this, EventArgs.Empty); };
            _slider.ValueChanged += (_, _) => { Invalidate(); Changed?.Invoke(this, EventArgs.Empty); };
            Controls.Add(_toggle);
            Controls.Add(_slider);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_toggle is null || _slider is null) return;
            _toggle.Bounds = new Rectangle(Theme.S(this, 6), (Height - _toggle.Height) / 2, _toggle.Width, _toggle.Height);
            _slider.Bounds = new Rectangle(Theme.S(this, 146), (Height - Theme.S(this, 22)) / 2, Math.Max(40, Width - Theme.S(this, 146) - Theme.S(this, 46)), Theme.S(this, 22));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var col = _toggle.Checked ? Theme.Text : Theme.TextDim;
            TextRenderer.DrawText(g, TrackTitle, Theme.FontLabel, new Rectangle(Theme.S(this, 44), 0, Theme.S(this, 98), Height), col, Theme.LeftCenter);
            TextRenderer.DrawText(g, _slider.Value + "%", Theme.FontTiny, new Rectangle(Width - Theme.S(this, 42), 0, Theme.S(this, 40), Height), col, Theme.RightCenter);
        }
    }

    private readonly MainForm _host;
    private LibraryClip _clip;
    private FfmpegMediaPlayer? _player;
    private string _ffmpegPath;
    private readonly string _ffprobePath;
    private readonly bool _startPlaying;
    private ClipMediaSource _source = new(string.Empty, null, false, null);
    private readonly ContextMenuStrip _deleteMenu = new();

    private readonly Label _titleLabel, _metaLabel, _timeLabel, _volumePctLabel, _exportStatus;
    private readonly FlatButton _playButton, _nameButton, _folderButton, _organizeButton, _volumeMuteButton, _pinButton, _deleteButton;
    private readonly ToolTip _tips = new() { AutoPopDelay = 8000, InitialDelay = 350, ShowAlways = true };
    private readonly FlatButton _changeFolderButton, _exportButton, _openFolderButton, _doneButton;
    private readonly VideoSurface _surface;
    private readonly SeekBar _seekBar;
    private readonly GainSlider _volumeSlider;
    private readonly DrawCard _mixCard, _exportCard, _trimCard;
    private readonly TrimTimeline _trimTimeline;
    private readonly TextBox _trimStartBox, _trimEndBox;
    private readonly FlatButton _trimApplyButton;
    private readonly Label _trimStatus;
    private CancellationTokenSource? _stripCts;
    private bool _trimSync;
    private readonly List<MixRow> _mixRows = [];
    private readonly DropdownBox _formatBox, _videoBox;
    private readonly ToggleSwitch _allVideoToggle;
    private readonly TextBox _folderBox, _rangeFromBox, _rangeToBox;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer _mixDebounce = new() { Interval = 260 };

    private bool _built, _exporting, _startingPlayback, _suppressMix, _suppressVideoChange, _ended, _trimBusy;
    private bool _cloudCachePending, _cloudCacheBusy;
    private CancellationTokenSource? _cloudCacheCts;
    private bool _showFolderButton, _showOrganizeButton, _showPinButton, _showDeleteButton;
    private string? _lastExportPath;
    private DateTime _lastUiUpdate = DateTime.MinValue;
    private int _selectedVideoTrack;

    private readonly bool _probeNoActivate, _probeMuteAudio;

    protected override bool ShowWithoutActivation => _probeNoActivate;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_probeNoActivate) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE (nur Smoke-Test)
            return cp;
        }
    }

    public ClipViewerForm(MainForm host, LibraryClip clip, bool startPlaying = true, bool probeNoActivate = false, bool probeMuteAudio = false)
    {
        _host = host;
        _clip = clip;
        _probeNoActivate = probeNoActivate;
        _probeMuteAudio = probeMuteAudio;
        _ffmpegPath = host.FfmpegPath;
        _ffprobePath = host.FfprobePath;
        _startPlaying = startPlaying;

        AutoScaleMode = AutoScaleMode.None;
        Text = "ClipStudio – " + ClipTitles.DisplayTitle(clip);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(Theme.S(this, 1010), Theme.S(this, 648));
        try { Icon = host.Icon; } catch { /* ignore */ }

        _titleLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.Text, Font = new Font(Theme.FontFamilySemibold, 13.5f, FontStyle.Regular, GraphicsUnit.Point), AutoEllipsis = true, UseMnemonic = false };
        _metaLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, UseMnemonic = false };
        Controls.Add(_titleLabel);
        Controls.Add(_metaLabel);

        // Stift direkt neben dem Clip-Titel = Umbenennen (wie in der Bibliothek)
        _nameButton = new FlatButton { Icon = AppIcon.Pencil, IconSize = 14, Style = ButtonStyle.Dark, Radius = 8, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _nameButton.Click += (_, _) => _ = RenameAsync();
        _tips.SetToolTip(_nameButton, "Rename clip (update MKV tag + file name)");
        _folderButton = new FlatButton { Text = "Open folder", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _folderButton.Click += (_, _) => OpenInExplorer(_clip.FilePath);
        _tips.SetToolTip(_folderButton, "Show clip in Explorer");
        _organizeButton = new FlatButton { Text = "Organize", Icon = AppIcon.Tag, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _organizeButton.Click += (_, _) => _ = OrganizeAsync();
        _tips.SetToolTip(_organizeButton, "Category, tags and hide clip from the gallery");
        _pinButton = new FlatButton { Text = "Save to PC", Icon = AppIcon.Save, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _pinButton.Click += (_, _) => _ = SaveCloudClipToPcAsync();
        _tips.SetToolTip(_pinButton, "Download this cloud-only clip to this PC");
        _deleteButton = new FlatButton { Icon = AppIcon.Trash, IconSize = 15, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Bg, ForegroundOverride = Theme.Red };
        _deleteButton.Click += (_, _) => ShowDeleteMenu();
        _tips.SetToolTip(_deleteButton, "Delete (Del) – move to the Recycle Bin / cloud trash; click for more options");
        _deleteMenu.BackColor = Theme.CardAlt;
        _deleteMenu.ForeColor = Theme.Text;
        _deleteMenu.Renderer = new DarkMenuRenderer();
        BuildDeleteMenu();
        Controls.AddRange([_nameButton, _folderButton, _organizeButton, _pinButton, _deleteButton]);
        _nameButton.BringToFront();
        _organizeButton.BringToFront();
        _pinButton.BringToFront();
        _deleteButton.BringToFront();

        _surface = new VideoSurface { CornerRadius = 12, ShowPlayGlyph = true, BackColor = Theme.Bg, FillColor = Theme.WaveBg, Enabled = false };
        Controls.Add(_surface);

        _playButton = new FlatButton { Text = "Play", Icon = AppIcon.Play, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _playButton.Click += (_, _) => TogglePlay();
        Controls.Add(_playButton);
        _timeLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontLabel, TextAlign = ContentAlignment.MiddleCenter, Text = "0:00 / 0:00" };
        Controls.Add(_timeLabel);
        _seekBar = new SeekBar { BackColor = Theme.Bg };
        _seekBar.SeekRequested += (_, seconds) => SeekTo(seconds);
        Controls.Add(_seekBar);

        _volumeMuteButton = new FlatButton { Text = "Volume", Icon = AppIcon.Speaker, IconSize = 13, Style = ButtonStyle.Ghost, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _volumeMuteButton.Click += (_, _) => { _volumeSlider.SetValueSilent(_volumeSlider.Value > 0 ? 0 : 100); ApplyVolume(); };
        Controls.Add(_volumeMuteButton);
        _volumeSlider = new GainSlider { BackColor = Theme.Bg, AccentColor = Theme.Accent, Minimum = 0, Maximum = 100 };
        _volumeSlider.SetValueSilent(100);
        _volumeSlider.ValueChanged += (_, _) => ApplyVolume();
        Controls.Add(_volumeSlider);
        _volumePctLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, TextAlign = ContentAlignment.MiddleLeft, Text = "100%" };
        Controls.Add(_volumePctLabel);

        _mixCard = MakeCard("AUDIO MIX");
        Controls.Add(_mixCard);
        _exportCard = MakeCard("EXPORT");
        Controls.Add(_exportCard);

        // Trim / cutter card (left column, below playback): cut the clip and overwrite the original MKV.
        _trimCard = MakeCard("TRIM CLIP");
        Controls.Add(_trimCard);
        _trimCard.Painter = PaintTrimCard;
        _trimTimeline = new TrimTimeline { BackColor = Theme.Card };
        _trimTimeline.ResetRange(clip.DurationSeconds > 0.05 ? clip.DurationSeconds : 0);
        _trimTimeline.RangeChanged += (_, _) => OnTrimRangeChanged();
        _trimTimeline.SeekRequested += (_, seconds) => SeekTo(seconds);
        TextBox MakeTrimBox() => new()
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall,
            TextAlign = HorizontalAlignment.Center, MaxLength = 10
        };
        _trimStartBox = MakeTrimBox();
        _trimEndBox = MakeTrimBox();
        _trimStartBox.Text = "0:00.0";
        _trimEndBox.Text = FormatTrimTime(clip.DurationSeconds);
        _trimApplyButton = new FlatButton { Text = "Trim & overwrite", Icon = AppIcon.Scissors, IconSize = 12, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 8, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _trimApplyButton.Click += async (_, _) => await ApplyTrimAsync();
        _trimStatus = new Label { BackColor = Theme.Card, ForeColor = Theme.TextMuted, Font = Theme.FontTiny, AutoEllipsis = true, UseMnemonic = false, Text = "Drag the handles or type times (I / O set start / end at the playhead) - saving overwrites the original MKV." };
        _trimCard.Controls.AddRange([_trimTimeline, _trimStartBox, _trimEndBox, _trimApplyButton, _trimStatus]);
        _trimStartBox.TextChanged += (_, _) => OnTrimBoxesChanged();
        _trimEndBox.TextChanged += (_, _) => OnTrimBoxesChanged();

        // Export-Karte
        _formatBox = new DropdownBox { BackColor = Theme.Card };
        _formatBox.SetItems(["MP4 · video + AAC", "MKV · video + Opus", "WAV · audio only", "MP3 · audio only", "OGG · audio only", "FLAC · audio only", "M4A · audio only"], 0);
        _formatBox.SelectedIndexChanged += (_, _) => UpdateExportControls();
        _exportCard.Controls.Add(_formatBox);

        // Zeitbereich für Audio-Only-Export (Soundboard): Start/Ende in Sekunden oder m:ss
        TextBox MakeRangeBox() => new()
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall,
            TextAlign = HorizontalAlignment.Center, MaxLength = 10, Visible = false
        };
        _rangeFromBox = MakeRangeBox();
        _rangeToBox = MakeRangeBox();
        _rangeFromBox.Text = "0:00";
        _rangeToBox.Text = FormatTime(clip.DurationSeconds);
        _exportCard.Controls.Add(_rangeFromBox);
        _exportCard.Controls.Add(_rangeToBox);

        _videoBox = new DropdownBox { BackColor = Theme.Card };
        _videoBox.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressVideoChange) return;
            _selectedVideoTrack = Math.Max(0, _videoBox.SelectedIndex);
            RestartPlayerPreservingPosition();
        };
        _exportCard.Controls.Add(_videoBox);

        _allVideoToggle = new ToggleSwitch { BackColor = Theme.Card };
        _allVideoToggle.CheckedChanged += (_, _) => UpdateExportControls();
        _exportCard.Controls.Add(_allVideoToggle);

        _folderBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall,
            Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        _exportCard.Controls.Add(_folderBox);
        _changeFolderButton = new FlatButton { Text = "…", Style = ButtonStyle.Dark, Radius = 8, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _changeFolderButton.Click += (_, _) => ChooseFolder();
        _exportCard.Controls.Add(_changeFolderButton);

        _exportButton = new FlatButton { Text = "Export", Icon = AppIcon.Save, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 10, BackColor = Theme.Card, Font = Theme.FontButton };
        _exportButton.Click += async (_, _) => await DoExportAsync();
        _exportCard.Controls.Add(_exportButton);

        _exportStatus = new Label { BackColor = Theme.Card, ForeColor = Theme.TextMuted, Font = Theme.FontTiny, AutoEllipsis = true, UseMnemonic = false, Text = "Video is copied without re-encoding; the mix below is used for the audio." };
        _exportCard.Controls.Add(_exportStatus);

        _openFolderButton = new FlatButton { Text = "Open folder", Icon = AppIcon.External, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Enabled = false };
        _openFolderButton.Click += (_, _) => OpenExportFolder();
        _exportCard.Controls.Add(_openFolderButton);
        _doneButton = new FlatButton { Text = "Done", Style = ButtonStyle.Ghost, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _doneButton.Click += (_, _) => Close();
        _exportCard.Controls.Add(_doneButton);

        _mixCard.Painter = PaintMixCard;
        _exportCard.Painter = PaintExportCard;

        _mixDebounce.Tick += (_, _) => { _mixDebounce.Stop(); ApplyMixToPlayer(); };
        _timer.Tick += (_, _) => OnTick();

        BuildMixerRows();
        // Mehr als 3 Spuren (z. B. Medal-Multi-Track mit Game/Mikrofon/Discord/…): Fenster wird entsprechend höher,
        // damit die Export-Karte nicht abgeschnitten wird.
        int needH = Math.Max(648, 474 + _mixRows.Count * 40);
        ClientSize = new Size(Theme.S(this, 1010), Theme.S(this, needH));
        if (clip.VideoTracks > 0 && (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))) _ffmpegPath = string.Empty;
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
        {
            _surface.PlaceholderTitle = "FFmpeg not found";
            _surface.PlaceholderSub = "Playback and export require FFmpeg.";
            _exportStatus.Text = "FFmpeg was not found – playback and export are unavailable.";
            _exportStatus.ForeColor = Theme.Amber;
        }
        else
        {
            _surface.PlaceholderTitle = clip.VideoTracks > 0 ? "Loading preview …" : "Audio only";
            _surface.PlaceholderSub = clip.VideoTracks > 0 ? clip.Monitors : "No video track – use the mixer and export on the right.";
        }
        ResolveSource();
        if (_clip.IsCloudOnly && _source.IsRemote)
        {
            _cloudCachePending = true;
            _surface.PlaceholderTitle = "Downloading cloud clip .";
            _surface.PlaceholderSub = "Saving into the local playback cache for smooth, offline-capable playback .";
        }
        UpdateHeader();
        UpdateExportControls();
        RefreshTrimAvailability();
        StartFilmstripLoad();
    }

    /// <summary>Downloads a cloud-only clip into cache\cloud\playback before playback/export (no token in FFmpeg args).</summary>
    private async Task LoadCloudClipToCacheAsync()
    {
        _cloudCachePending = false;
        _cloudCacheBusy = true;
        _cloudCacheCts?.Dispose();
        _cloudCacheCts = new CancellationTokenSource();
        var ct = _cloudCacheCts.Token;
        var lastUi = DateTime.MinValue;
        var progress = new Progress<double>(p =>
        {
            if (!_cloudCacheBusy) return;
            var now = DateTime.UtcNow;
            if ((now - lastUi).TotalMilliseconds < 120 && p < 0.99) return;
            lastUi = now;
            _surface.PlaceholderSub = $"Downloading cloud clip into playback cache . {Math.Clamp(p * 100, 0, 100):0}%";
            _surface.Invalidate();
        });
        try
        {
            string? cached = await CloudPlaybackCache.EnsureAsync(_host.CloudApi, _clip, AppPaths.DataDir, _host.Settings.Cloud.CacheMaxGb, progress, ct);
            if (IsDisposed || !IsHandleCreated) return;
            _cloudCacheBusy = false;
            if (cached == null)
            {
                // Never fall back to passing the device token on an FFmpeg command line: cloud-only clips are always
                // served from the local playback cache (or reported as unavailable).
                string reason = _host.CloudIndex.Online
                    ? "Cloud clip could not be downloaded into the local playback cache."
                    : "Cloud clip is not cached and the cloud is offline.";
                _source = new ClipMediaSource(string.Empty, null, false, reason);
                _surface.PlaceholderTitle = _host.CloudIndex.Online ? "Download failed" : "Cloud clip not cached";
                _surface.PlaceholderSub = _host.CloudIndex.Online
                    ? "The cloud clip could not be saved to cache\\cloud\\playback. Check disk space / connection and try again."
                    : "Connect to the cloud once to cache this clip for offline playback.";
                _surface.Invalidate();
                _exportStatus.Text = reason;
                _exportStatus.ForeColor = Theme.Amber;
                UpdateTransport();
                return;
            }
            ResolveSource();
            UpdateExportControls();
            _host.SettingsPageControl?.UpdateStorageInfo();
            _host.SettingsPageControl?.RefreshCloudStatus();
            SetExportStatus("Cloud clip downloaded to the playback cache (available offline).", Theme.Green);
            if (_source.IsAvailable)
            {
                if (_startPlaying) StartPlayback(0);
                else { UpdateTransport(); _surface.RefreshFrame(); }
            }
        }
        catch (OperationCanceledException) { _cloudCacheBusy = false; }
        catch (Exception ex)
        {
            Log.Warn("Cloud clip cache download failed", ex);
            _cloudCacheBusy = false;
            if (IsDisposed) return;
            _source = new ClipMediaSource(string.Empty, null, false, "Cloud clip cache download failed: " + ex.Message);
            _surface.PlaceholderTitle = "Download failed";
            _surface.PlaceholderSub = ex.Message;
            _surface.Invalidate();
            _exportStatus.Text = _source.Error;
            _exportStatus.ForeColor = Theme.Amber;
            UpdateTransport();
        }
    }

    private void ResolveSource()
    {
        _source = ClipSourceResolver.Resolve(_host.Settings, _clip, _host.CloudIndex.BaseUrl);
        if (!_source.IsAvailable)
        {
            _surface.PlaceholderTitle = _clip.IsCloudOnly ? "Cloud clip unavailable" : "Clip file not found";
            _surface.PlaceholderSub = _source.Error ?? "The clip source is not available.";
            _exportStatus.Text = _source.Error ?? "The clip source is not available.";
            _exportStatus.ForeColor = Theme.Amber;
        }
    }

    private void BuildDeleteMenu()
    {
        _deleteMenu.Items.Clear();
        _deleteMenu.Items.Add("Remove from this PC…", null, async (_, _) => await RemoveFromThisPcAsync());
        _deleteMenu.Items.Add("Delete from cloud…", null, async (_, _) => await DeleteFromCloudAsync());
        _deleteMenu.Items.Add(new ToolStripSeparator());
        _deleteMenu.Items.Add("Delete everywhere…", null, async (_, _) => await DeleteEverywhereAsync());
    }

    private void ShowDeleteMenu()
    {
        if (_deleteMenu.Items.Count >= 3)
        {
            _deleteMenu.Items[0].Enabled = _clip.IsLocal;
            _deleteMenu.Items[1].Enabled = _clip.IsCloud;
            _deleteMenu.Items[3].Enabled = _clip.IsLocal || _clip.IsCloud;
        }
        _deleteMenu.Show(_deleteButton, new Point(0, _deleteButton.Height));
    }

    private static DrawCard MakeCard(string title) => new()
    {
        FillColor = Theme.Card, BorderColor = Theme.Border, Radius = 16, BackColor = Theme.Bg,
        Painter = (g, c) => TextRenderer.DrawText(g, title, Theme.FontSection, new Rectangle(Theme.S(c, 12), Theme.S(c, 10), c.Width - Theme.S(c, 24), Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter)
    };

    private void UpdateHeader()
    {
        bool untitled = ClipTitles.IsUntitled(_clip);
        _titleLabel.Text = ClipTitles.DisplayTitle(_clip);
        string auto = untitled && ClipTitles.SplitMonitors(_clip.Monitors).Length > 0 ? "Auto title: " + ClipTitles.AutoTitle(_clip.Monitors) + "  ·  " : string.Empty;
        string presence = _host.Settings.Cloud.Enabled ? "  ·  " + CloudLibraryState.DescribePresence(_clip) : string.Empty;
        _metaLabel.Text = auto + UiFormat.ClipTitle(_clip.RecordedAtLocal) + "  ·  " + UiFormat.ClipMeta(_clip) + presence;
        Text = "ClipStudio – " + ClipTitles.DisplayTitle(_clip);
        _showFolderButton = _clip.IsLocal;
        _showOrganizeButton = _clip.IsLocal && !_clip.IsCloudOnly;
        _showDeleteButton = _clip.IsLocal || _clip.IsCloud;
        _showPinButton = _clip.IsCloudOnly;
        _folderButton.Visible = _showFolderButton;
        _organizeButton.Visible = _showOrganizeButton;
        _deleteButton.Visible = _showDeleteButton;
        _pinButton.Visible = _showPinButton;
        if (_built) LayoutChildren();
    }

    private async Task SaveCloudClipToPcAsync()
    {
        if (!_clip.IsCloudOnly) return;
        bool wasPlaying = _player?.IsPlaying == true;
        double pos = _player?.PositionSeconds ?? 0;
        if (!await _host.DownloadCloudClipAsync(_clip)) return;
        var local = _host.GetMergedLibraryClips().FirstOrDefault(c => string.Equals(c.Id, _clip.Id, StringComparison.OrdinalIgnoreCase));
        if (local != null)
        {
            StopAndDropPlayer();
            _clip = local;
            ResolveSource();
            UpdateHeader();
            CreatePlayer(pos, autoplay: wasPlaying);
            UpdateTransport();
            SetExportStatus("Saved to this PC.", Theme.Green);
        }
    }

    private async Task OrganizeAsync()
    {
        if (_clip.IsCloudOnly || !_clip.IsLocal) return;
        try
        {
            var all = _host.Library.GetAll();
            var categories = all.Select(c => c.Category).Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
            var tags = all.SelectMany(c => ClipOrganization.SplitTags(c.Tags))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
            using var dlg = new OrganizeClipDialog(_host, _clip, categories, tags);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SetExportStatus("Saving category and tags …", Theme.Amber);
            _clip = await _host.Library.UpdateClipMetadataAsync(_clip, dlg.Category, dlg.Tags, dlg.Hidden);
            UpdateHeader();
            string extra = _clip.Hidden ? " · hidden from library" : string.Empty;
            SetExportStatus($"Organized{(string.IsNullOrEmpty(_clip.Category) ? string.Empty : " · " + _clip.Category)}{extra}.", Theme.Green);
            _host.SetToast("Clip details saved.", ToastKind.Info, 3);
        }
        catch (Exception ex)
        {
            Log.Warn("Organizing clip failed", ex);
            SetExportStatus("Could not save category/tags: " + ex.Message, Theme.Red);
        }
    }

    private async Task RemoveFromThisPcAsync()
    {
        if (!_clip.IsLocal) return;
        string message = _clip.IsCloud
            ? "Move the local clip to the Recycle Bin? The clip stays in the cloud and remains available there."
            : "This clip is not in the cloud. Move the local MKV file to the Recycle Bin?";
        var r = MessageBox.Show(this, message, "Move to Recycle Bin", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes) return;
        StopAndDropPlayer();
        _host.RemoveFromThisPc(_clip);
        Close();
    }

    /// <summary>Delete key: local clips go to the Windows Recycle Bin; cloud-only clips go to the cloud trash.</summary>
    private async Task QuickDeleteAsync()
    {
        if (_exporting || _trimBusy) return;
        if (_clip.IsLocal)
        {
            await RemoveFromThisPcAsync();
        }
        else if (_clip.IsCloud)
        {
            await DeleteFromCloudAsync();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (!_trimBusy) Close();
            return;
        }
        if (_trimBusy) return;
        // While typing in a text box (trim/range/folder fields) all keys edit the text instead.
        if (ActiveControl is TextBoxBase) return;
        if (e.KeyCode == Keys.Delete)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _ = QuickDeleteAsync();
            return;
        }
        if (e.Control || e.Alt) return;
        double duration = _clip.DurationSeconds > 0.05 ? _clip.DurationSeconds : 0;
        double pos = _player?.PositionSeconds ?? _seekBar.Position;
        switch (e.KeyCode)
        {
            case Keys.Space:
                e.Handled = true;
                e.SuppressKeyPress = true;
                TogglePlay();
                return;
            case Keys.Left:
            case Keys.Right:
            {
                double step = e.Shift ? 0.1 : 1.0;
                double target = pos + (e.KeyCode == Keys.Left ? -step : step);
                SeekTo(Math.Clamp(target, 0, duration > 0 ? duration : Math.Max(0, target)));
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            case Keys.Home:
                SeekTo(0);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            case Keys.End:
                if (duration > 0) SeekTo(duration);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            case Keys.I:
                SetTrimBoundary(start: true);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            case Keys.O:
                SetTrimBoundary(start: false);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
        }
    }

    private async Task DeleteFromCloudAsync()
    {
        if (!_clip.IsCloud) return;
        var r = MessageBox.Show(this,
            "Delete this clip from the cloud?\n\nIt is moved to the cloud trash (purged after the retention period) and all share links for it stop working.\nA local copy on this PC is kept.",
            "Delete from cloud", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes) return;
        if (!await _host.DeleteFromCloudAsync(_clip.Id)) return;
        var merged = _host.GetMergedLibraryClips().FirstOrDefault(c => string.Equals(c.Id, _clip.Id, StringComparison.OrdinalIgnoreCase));
        if (merged != null)
        {
            _clip = merged;
            UpdateHeader();
            SetExportStatus("Deleted from cloud – the local copy stays on this PC.", Theme.Green);
        }
        else
        {
            StopAndDropPlayer();
            Close();
        }
    }

    private async Task DeleteEverywhereAsync()
    {
        if (!_clip.IsLocal && !_clip.IsCloud) return;
        var r = MessageBox.Show(this,
            _clip.IsCloud
                ? "Delete this clip everywhere?\n\nThe cloud copy is moved to the cloud trash (share links stop working) and the local MKV file on this PC is moved to the Windows Recycle Bin."
                : "Delete this clip on this PC?\n\nThe local MKV file is moved to the Windows Recycle Bin (it is not in the cloud).",
            "Delete everywhere", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes) return;
        if (!await _host.DeleteEverywhereAsync(_clip)) return;
        StopAndDropPlayer();
        Close();
    }

    private void BuildMixerRows()
    {
        foreach (var r in _mixRows) { _mixCard.Controls.Remove(r); r.Dispose(); }
        _mixRows.Clear();
        var titles = _clip.GetAudioTitleList();
        bool hasStems = titles.Any(t => t.Equals("Microphone", StringComparison.OrdinalIgnoreCase) || t.Equals("Mikrofon", StringComparison.OrdinalIgnoreCase) ||
                                        t.Equals("Discord", StringComparison.OrdinalIgnoreCase) || t.Equals("PC Audio", StringComparison.OrdinalIgnoreCase) || t.Equals("PC-Audio", StringComparison.OrdinalIgnoreCase));
        _suppressMix = true;
        for (int i = 0; i < titles.Length; i++)
        {
            // "Mix" (ClipStudio master) und "All Audio" (Medal import) sind bereits der komplette Mix aller Spuren –
            // sie werden nicht zusätzlich zu den Einzelspuren abgespielt/gemischt, sonst würde jede Änderung an den
            // Einzelspuren vom Mix übertönt bzw. doppelt klingen.
            if (hasStems && MediaCommands.IsMixTrackTitle(titles[i])) continue;
            var row = new MixRow(i, titles[i]);
            row.Changed += (_, _) => { if (!_suppressMix) _mixDebounce.Stop(); _mixDebounce.Start(); };
            _mixRows.Add(row);
            _mixCard.Controls.Add(row);
        }
        if (_mixRows.Count == 0 && _clip.AudioTracks > 0) { var row = new MixRow(0, "Audio"); _mixRows.Add(row); _mixCard.Controls.Add(row); }
        _suppressMix = false;
    }

    private List<AudioMixStem> CurrentStems() => _mixRows.Select(r => new AudioMixStem(r.StreamIndex, r.Gain, r.IsEnabled)).ToList();

    private void OnMixChanged()
    {
        if (_suppressMix) return;
        _mixDebounce.Stop();
        _mixDebounce.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_built) return;
        _built = true;
        try { int dark = 1; _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { /* ignore */ }
        // Video-Spuren in das Dropdown füllen
        var vTitles = _clip.GetVideoTitleList();
        _suppressVideoChange = true;
        _videoBox.SetItems(vTitles.Length > 0 ? vTitles : ["No video"], 0);
        _suppressVideoChange = false;
        UpdateExportControls();
        LayoutChildren();
    }

    private void LayoutChildren()
    {
        if (!_built) return;
        int pad = Theme.S(this, 16);
        int top = Theme.S(this, 10);
        int btnH = Theme.S(this, 32);
        int bx = ClientSize.Width - pad;
        void PlaceTop(FlatButton b, bool shown, int w)
        {
            // Control.Visible is false while the form itself is still hidden (e.g. during OnHandleCreated), so use our
            // own logical visibility flags – otherwise buttons would keep their default bounds at (0, 0).
            b.Visible = shown;
            if (!shown) return;
            b.Bounds = new Rectangle(bx - w, top, w, btnH);
            bx -= w + Theme.S(this, 6);
        }
        PlaceTop(_folderButton, _showFolderButton, Theme.S(this, 114));
        PlaceTop(_deleteButton, _showDeleteButton, Theme.S(this, 42));
        PlaceTop(_pinButton, _showPinButton, Theme.S(this, 116));
        PlaceTop(_organizeButton, _showOrganizeButton, Theme.S(this, 104));
        int titleMax = Math.Max(Theme.S(this, 80), bx - pad - Theme.S(this, 42));
        int titleW = Math.Min(titleMax, Math.Min(Theme.S(this, 660), TextRenderer.MeasureText(_titleLabel.Text, _titleLabel.Font, new Size(4000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + Theme.S(this, 16)));
        // +14 logisch: Label-Innenabstand, damit der Titel nicht abgeschnitten wird ("Untit...")
        _titleLabel.Bounds = new Rectangle(pad, top, Math.Max(Theme.S(this, 60), titleW), Theme.S(this, 28));
        _nameButton.Bounds = new Rectangle(_titleLabel.Right + Theme.S(this, 6), top + Theme.S(this, 2), Theme.S(this, 30), Theme.S(this, 26));
        _metaLabel.Bounds = new Rectangle(pad, top + Theme.S(this, 28), Math.Min(Theme.S(this, 660), Math.Max(Theme.S(this, 160), ClientSize.Width - pad * 2 - Theme.S(this, 330))), Theme.S(this, 18));

        int bodyTop = top + Theme.S(this, 54);
        int rightX = Theme.S(this, 694), rightW = ClientSize.Width - pad - rightX;
        int leftW = rightX - Theme.S(this, 14) - pad;
        // Video is capped at 300 logical height so the trim filmstrip gets a comfortable area below the controls.
        int videoH = Math.Min((int)Math.Round(leftW * 9.0 / 16.0), Theme.S(this, 300));
        int videoW = (int)Math.Round(videoH * 16.0 / 9.0);
        int videoX = pad + (leftW - videoW) / 2;
        _surface.Bounds = new Rectangle(videoX, bodyTop, videoW, videoH);

        int rowY = bodyTop + videoH + Theme.S(this, 12);
        _playButton.Bounds = new Rectangle(pad, rowY, Theme.S(this, 104), Theme.S(this, 38));
        _timeLabel.Bounds = new Rectangle(pad + Theme.S(this, 112), rowY, Theme.S(this, 112), Theme.S(this, 38));
        _seekBar.Bounds = new Rectangle(pad + Theme.S(this, 232), rowY, leftW - Theme.S(this, 232), Theme.S(this, 38));

        int volY = rowY + Theme.S(this, 50);
        _volumeMuteButton.Bounds = new Rectangle(pad, volY, Theme.S(this, 96), Theme.S(this, 30));
        _volumeSlider.Bounds = new Rectangle(pad + Theme.S(this, 108), volY + Theme.S(this, 4), Theme.S(this, 240), Theme.S(this, 22));
        _volumePctLabel.Bounds = new Rectangle(pad + Theme.S(this, 356), volY, Theme.S(this, 56), Theme.S(this, 30));

        // Trim card below the volume row: filmstrip timeline (draggable handles) + precise time fields + save button
        int trimY = volY + Theme.S(this, 42);
        int trimH = Math.Max(Theme.S(this, 140), ClientSize.Height - Theme.S(this, 14) - trimY);
        _trimCard.Bounds = new Rectangle(pad, trimY, leftW, trimH);
        int innerW0 = leftW - Theme.S(this, 24);
        _trimTimeline.Bounds = new Rectangle(Theme.S(this, 12), Theme.S(this, 30), innerW0, Theme.S(this, 64));
        _trimStartBox.Bounds = new Rectangle(Theme.S(this, 48), Theme.S(this, 102), Theme.S(this, 86), Theme.S(this, 26));
        _trimEndBox.Bounds = new Rectangle(Theme.S(this, 152), Theme.S(this, 102), Theme.S(this, 86), Theme.S(this, 26));
        _trimApplyButton.Bounds = new Rectangle(Theme.S(this, 254), Theme.S(this, 102), Math.Max(Theme.S(this, 120), leftW - Theme.S(this, 266)), Theme.S(this, 26));
        _trimStatus.Bounds = new Rectangle(Theme.S(this, 12), Theme.S(this, 136), innerW0, Theme.S(this, 16));

        int mixH = Theme.S(this, 70) + Math.Max(1, _mixRows.Count) * Theme.S(this, 40) + Theme.S(this, 10);
        _mixCard.Bounds = new Rectangle(rightX, bodyTop, rightW, mixH);
        int innerW = rightW - Theme.S(this, 24);
        for (int i = 0; i < _mixRows.Count; i++)
            _mixRows[i].Bounds = new Rectangle(Theme.S(this, 12), Theme.S(this, 34) + i * Theme.S(this, 40), innerW, Theme.S(this, 38));

        int ey = _mixCard.Bottom + Theme.S(this, 10);
        int eh = Math.Max(Theme.S(this, 250), ClientSize.Height - Theme.S(this, 14) - ey);
        _exportCard.Bounds = new Rectangle(rightX, ey, rightW, eh);
        int x0 = Theme.S(this, 12), w0 = innerW;
        int fieldX = Theme.S(this, 70), fieldW = Math.Max(Theme.S(this, 120), w0 - Theme.S(this, 58));
        int y = Theme.S(this, 34);
        _formatBox.Bounds = new Rectangle(fieldX, y, fieldW, Theme.S(this, 27));
        y += Theme.S(this, 33);
        _videoBox.Bounds = new Rectangle(fieldX, y, fieldW, Theme.S(this, 27));
        int rangeW = Math.Max(Theme.S(this, 50), (fieldW - Theme.S(this, 24)) / 2);
        _rangeFromBox.Bounds = new Rectangle(fieldX, y, rangeW, Theme.S(this, 27));
        _rangeToBox.Bounds = new Rectangle(fieldX + rangeW + Theme.S(this, 24), y, rangeW, Theme.S(this, 27));
        y += Theme.S(this, 33);
        _allVideoToggle.Bounds = new Rectangle(fieldX, y + Theme.S(this, 2), Theme.S(this, 36), Theme.S(this, 20));
        y += Theme.S(this, 30);
        int boxH = Theme.S(this, 27);
        _folderBox.Bounds = new Rectangle(x0, y, w0 - Theme.S(this, 64), boxH);
        _changeFolderButton.Bounds = new Rectangle(x0 + w0 - Theme.S(this, 58), y, Theme.S(this, 58), boxH);
        y += Theme.S(this, 38);
        _exportButton.Bounds = new Rectangle(x0, y, w0, Theme.S(this, 38));
        y += Theme.S(this, 46);
        _exportStatus.Bounds = new Rectangle(x0, y, w0, Theme.S(this, 32));
        y += Theme.S(this, 38);
        _openFolderButton.Bounds = new Rectangle(x0, y, Theme.S(this, 128), Theme.S(this, 30));
        _doneButton.Bounds = new Rectangle(x0 + w0 - Theme.S(this, 100), y, Theme.S(this, 100), Theme.S(this, 30));
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutChildren(); }

    // ---------------------------------------------------------------- Zeichnung der Karten-Labels

    private void PaintMixCard(Graphics g, DrawCard c)
    {
        TextRenderer.DrawText(g, "AUDIO MIX", Theme.FontSection, new Rectangle(Theme.S(c, 12), Theme.S(c, 10), c.Width - Theme.S(c, 24), Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter);
        if (_mixRows.Count == 0)
            TextRenderer.DrawText(g, _clip.AudioTracks == 0 ? "This clip has no audio tracks." : "–", Theme.FontSmall, new Rectangle(Theme.S(c, 12), Theme.S(c, 40), c.Width - Theme.S(c, 24), Theme.S(c, 24)), Theme.TextMuted, Theme.LeftCenter);
        int hy = Theme.S(c, 34) + _mixRows.Count * Theme.S(c, 40) + Theme.S(c, 2);
        if (hy + Theme.S(c, 18) <= c.Height + Theme.S(c, 12))
            TextRenderer.DrawText(g, "Mix applies to playback and export.", Theme.FontTiny, new Rectangle(Theme.S(c, 12), hy, c.Width - Theme.S(c, 24), Theme.S(c, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintTrimCard(Graphics g, DrawCard c)
    {
        TextRenderer.DrawText(g, "TRIM CLIP", Theme.FontSection, new Rectangle(Theme.S(c, 12), Theme.S(c, 10), c.Width - Theme.S(c, 24), Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Trim", Theme.FontSmall, new Rectangle(Theme.S(c, 12), Theme.S(c, 102), Theme.S(c, 34), Theme.S(c, 26)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "to", Theme.FontSmall, new Rectangle(Theme.S(c, 134), Theme.S(c, 102), Theme.S(c, 18), Theme.S(c, 26)), Theme.TextMuted, Theme.CenterCenter);
    }

    // ---------------------------------------------------------------- Trim / cutter

    private static string FormatTrimTime(double seconds)
    {
        long tenths = (long)Math.Round(Math.Max(0, seconds) * 10);
        long m = tenths / 600, rem = tenths % 600;
        return string.Create(CultureInfo.InvariantCulture, $"{m}:{rem / 10:00}.{rem % 10}");
    }

    private void SetTrimStatus(string text, Color color)
    {
        if (_trimStatus == null || _trimStatus.IsDisposed) return;
        _trimStatus.Text = text;
        _trimStatus.ForeColor = color;
    }

    private void RefreshTrimAvailability()
    {
        if (_trimStartBox == null || _trimApplyButton == null) return;
        bool local = _clip.IsLocal && !_clip.IsCloudOnly && !string.IsNullOrEmpty(_clip.FilePath) && File.Exists(_clip.FilePath);
        bool ff = !string.IsNullOrWhiteSpace(_ffmpegPath) && File.Exists(_ffmpegPath);
        bool enabled = local && ff && !_trimBusy;
        _trimStartBox.Enabled = enabled;
        _trimEndBox.Enabled = enabled;
        _trimApplyButton.Enabled = enabled;
        if (_trimBusy) return;
        if (!local) { SetTrimStatus("Trimming is only available for local clip files.", Theme.TextMuted); return; }
        if (!ff) { SetTrimStatus("FFmpeg was not found - trimming is unavailable.", Theme.Amber); return; }
        UpdateTrimPreview();
    }

    private void UpdateTrimPreview()
    {
        if (_trimStatus == null || _trimBusy) return;
        if (TryParseTime(_trimStartBox.Text, out double s) && TryParseTime(_trimEndBox.Text, out double e) && e > s + 0.05)
        {
            if (_clip.DurationSeconds > 0.05)
            {
                if (e > _clip.DurationSeconds) e = _clip.DurationSeconds;
                _trimTimeline.StartTime = s;
                _trimTimeline.EndTime = e;
            }
            SetTrimStatus($"New length: {FormatTrimTime(e - s)} (from {FormatTrimTime(s)} to {FormatTrimTime(e)}). Drag the handles or type times - Trim overwrites the original MKV.", Theme.TextMuted);
        }
        else
        {
            SetTrimStatus("Drag the handles or type Start/End in seconds or m:ss (e.g. 0:03.5). Trim overwrites the original MKV.", Theme.TextMuted);
        }
    }

    private void OnTrimBoxesChanged()
    {
        if (_trimSync) return;
        UpdateTrimPreview();
    }

    private void OnTrimRangeChanged()
    {
        if (_trimBusy) return;
        _trimSync = true;
        try
        {
            _trimStartBox.Text = FormatTrimTime(_trimTimeline.StartTime);
            _trimEndBox.Text = FormatTrimTime(_trimTimeline.EndTime);
        }
        finally { _trimSync = false; }
        double s = _trimTimeline.StartTime, e = _trimTimeline.EndTime;
        SetTrimStatus($"New length: {FormatTrimTime(e - s)} (from {FormatTrimTime(s)} to {FormatTrimTime(e)}). Trim overwrites the original MKV.", Theme.TextMuted);
    }

    /// <summary>Generates a 16-frame filmstrip of the clip in the background (FFmpeg → temp JPEGs → Bitmaps).</summary>
    private void StartFilmstripLoad()
    {
        if (_clip.VideoTracks <= 0 || _clip.IsCloudOnly || string.IsNullOrEmpty(_clip.FilePath) || !File.Exists(_clip.FilePath)) return;
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath)) return;
        string input = _clip.FilePath;
        double dur = _clip.DurationSeconds > 0.1 ? _clip.DurationSeconds : 10;
        _stripCts = new CancellationTokenSource();
        var ct = _stripCts.Token;
        _ = Task.Run(async () =>
        {
            string dir = Path.Combine(AppPaths.WorkRoot, "strip-" + Guid.NewGuid().ToString("N")[..8]);
            var frames = new List<Bitmap>();
            try
            {
                Directory.CreateDirectory(dir);
                const int n = 16;
                double fps = Math.Clamp(n / Math.Max(0.2, dur), 0.05, 60);
                string fpsText = fps.ToString("0.####", CultureInfo.InvariantCulture);
                string pattern = Path.Combine(dir, "f_%03d.jpg");
                var psi = new ProcessStartInfo(_ffmpegPath)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                };
                foreach (var a in new[] { "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", "0", "-i", input, "-an", "-sn", "-dn",
                    "-vf", $"fps={fpsText}:round=up,scale=160:90:force_original_aspect_ratio=increase,crop=160:90",
                    "-frames:v", n.ToString(CultureInfo.InvariantCulture), "-q:v", "5", pattern }) psi.ArgumentList.Add(a);
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    var errTask = proc.StandardError.ReadToEndAsync(ct);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    try { await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                    catch { try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ } }
                    _ = await errTask.ConfigureAwait(false);
                }
                foreach (var f in Directory.GetFiles(dir, "f_*.jpg").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var tmp = Image.FromStream(fs);
                        frames.Add(new Bitmap(tmp));
                    }
                    catch { /* skip broken frame */ }
                }
            }
            catch (Exception ex) { Log.Warn("Filmstrip could not be generated", ex); }
            finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore */ } }
            if (ct.IsCancellationRequested || frames.Count == 0)
            {
                foreach (var f in frames) f.Dispose();
                return;
            }
            try
            {
                if (IsDisposed || !IsHandleCreated) { foreach (var f in frames) f.Dispose(); return; }
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) { foreach (var f in frames) f.Dispose(); return; }
                    _trimTimeline.SetFrames(frames);
                }));
            }
            catch { foreach (var f in frames) f.Dispose(); }
        });
    }

    private void SetTrimBusy(bool busy)
    {
        _trimBusy = busy;
        _doneButton.Enabled = !busy;
        _exportButton.Enabled = !busy && (!string.IsNullOrWhiteSpace(_ffmpegPath) && File.Exists(_ffmpegPath));
        RefreshTrimAvailability();
    }

    private void SetTrimBoundary(bool start)
    {
        if (_trimBusy) return;
        double dur = _clip.DurationSeconds;
        double pos = _player?.PositionSeconds ?? _seekBar.Position;
        if (dur > 0.05) pos = Math.Clamp(pos, 0, dur);
        TryParseTime(_trimStartBox.Text, out double curStart);
        TryParseTime(_trimEndBox.Text, out double curEnd);
        if (start)
        {
            double max = curEnd > 0.2 ? curEnd - 0.2 : Math.Max(0, dur - 0.2);
            if (dur > 0.05) max = Math.Min(max, dur);
            pos = Math.Clamp(pos, 0, Math.Max(0, max));
            _trimStartBox.Text = FormatTrimTime(pos);
        }
        else
        {
            double min = curStart + 0.2;
            if (dur > 0.05) pos = Math.Min(pos, dur);
            pos = Math.Max(pos, min);
            _trimEndBox.Text = FormatTrimTime(pos);
        }
        UpdateTrimPreview();
    }

    private async Task ApplyTrimAsync()
    {
        if (_trimBusy || _exporting) return;
        if (!_clip.IsLocal || _clip.IsCloudOnly || string.IsNullOrEmpty(_clip.FilePath) || !File.Exists(_clip.FilePath))
        {
            SetTrimStatus("Trimming is only available for local clip files.", Theme.Amber);
            return;
        }
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
        {
            SetTrimStatus("FFmpeg was not found.", Theme.Red);
            return;
        }
        double dur = _clip.DurationSeconds;
        if (!TryParseTime(_trimStartBox.Text, out double start))
        {
            SetTrimStatus("Invalid start time - use seconds or m:ss (e.g. 0:03.5).", Theme.Amber);
            return;
        }
        if (!TryParseTime(_trimEndBox.Text, out double end))
        {
            SetTrimStatus("Invalid end time - use seconds or m:ss (e.g. 0:05.0).", Theme.Amber);
            return;
        }
        start = Math.Max(0, start);
        if (dur > 0.05) end = Math.Min(end, dur);
        double newDur = end - start;
        if (newDur < 0.2)
        {
            SetTrimStatus("The trimmed clip must be at least 0.2 seconds long.", Theme.Amber);
            return;
        }
        if (dur > 0.05 && start < 0.02 && end > dur - 0.02)
        {
            SetTrimStatus("Nothing to trim - the whole clip is selected.", Theme.Amber);
            return;
        }
        var confirm = MessageBox.Show(this,
            $"Trim the clip to {FormatTrimTime(newDur)}?\n\nThe original MKV file will be overwritten (video and audio are re-encoded to H.264/AAC). This cannot be undone.",
            "Trim clip", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes) return;

        try { if (_player?.IsPlaying == true) _player.Pause(); } catch { /* ignore */ }
        SetTrimBusy(true);
        SetTrimStatus($"Trimming clip to {FormatTrimTime(newDur)} - re-encoding video and audio ...", Theme.Amber);
        try
        {
            var progress = new Progress<string>(msg => { if (!IsDisposed) SetTrimStatus(msg, Theme.Amber); });
            var updated = await _host.Library.TrimAsync(_clip, start, end, progress);
            StopAndDropPlayer();
            try { _host.OnTrimmedClip(_clip, updated); } catch (Exception ex) { Log.Warn("Cloud re-upload after trimming could not be queued", ex); }
            _host.SettingsPageControl?.UpdateStorageInfo();
            _host.UpdateFreeSpace();
            _host.SetToast($"Clip trimmed to {FormatTrimTime(updated.DurationSeconds)}: {ClipTitles.DisplayTitle(updated)}", ToastKind.Info, 5);
            _trimBusy = false;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("Trimming clip failed", ex);
            SetTrimBusy(false);
            SetTrimStatus("Trim failed: " + ex.Message, Theme.Red);
        }
    }

    private void PaintExportCard(Graphics g, DrawCard c)
    {
        TextRenderer.DrawText(g, "EXPORT", Theme.FontSection, new Rectangle(Theme.S(c, 12), Theme.S(c, 10), c.Width - Theme.S(c, 24), Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter);
        void L(string t, int x, int y, int w) => TextRenderer.DrawText(g, t, Theme.FontSmall, new Rectangle(Theme.S(c, x), Theme.S(c, y), Theme.S(c, w), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        L("Format", 12, 34, 56);
        if (IsAudioOnly)
        {
            L("Range", 12, 67, 56);
            int innerW = c.Width - Theme.S(c, 24);
            int fieldW = Math.Max(Theme.S(c, 120), innerW - Theme.S(c, 58));
            int rangeW = Math.Max(Theme.S(c, 50), (fieldW - Theme.S(c, 24)) / 2);
            TextRenderer.DrawText(g, "to", Theme.FontSmall, new Rectangle(Theme.S(c, 70) + rangeW + Theme.S(c, 2), Theme.S(c, 67), Theme.S(c, 20), Theme.S(c, 27)), Theme.TextMuted, Theme.CenterCenter);
            TextRenderer.DrawText(g, $"Seconds or m:ss · max {FormatTime(_clip.DurationSeconds)}", Theme.FontTiny, new Rectangle(Theme.S(c, 70), Theme.S(c, 98), innerW - Theme.S(c, 58), Theme.S(c, 22)), Theme.TextDim, Theme.LeftCenter);
        }
        else
        {
            L("Video", 12, 67, 56);
            TextRenderer.DrawText(g, "All video tracks (MKV only)", Theme.FontSmall, new Rectangle(Theme.S(c, 112), Theme.S(c, 98), c.Width - Theme.S(c, 124), Theme.S(c, 22)), Theme.Text, Theme.LeftCenter);
        }
        L("Folder", 12, 130, 56);
    }

    // ---------------------------------------------------------------- Wiedergabe

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
        if (_cloudCachePending) { _ = LoadCloudClipToCacheAsync(); return; }
        if (_startPlaying) StartPlayback(0);
        else { UpdateTransport(); _surface.RefreshFrame(); }
    }

    private int VideoStreamIndex => _clip.VideoTracks > 0 && _clip.VideoTracks > _selectedVideoTrack ? _selectedVideoTrack : -1;

    private FfmpegMediaPlayer CreatePlayer(double startPos, bool autoplay)
    {
        int vIdx = VideoStreamIndex;
        int w = 960, h = 540;
        var p = new FfmpegMediaPlayer(_ffmpegPath, _source.Input, vIdx, w, h, 30, loop: false, audioEnabled: !_probeMuteAudio, _clip.DurationSeconds, CurrentStems(), null);
        _player?.Dispose();
        _player = p;
        _surface.Player = p;
        ApplyVolumeTo(_player);
        if (autoplay) _player.Play(startPos);
        return p;
    }

    private void StartPlayback(double fromSeconds)
    {
        if (_startingPlayback) return;
        _startingPlayback = true;
        try
        {
            if (!_source.IsAvailable)
            {
                _exportStatus.Text = _source.Error ?? "The clip source is not available.";
                _exportStatus.ForeColor = Theme.Amber;
                return;
            }
            if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
            {
                _exportStatus.Text = "FFmpeg was not found – playback is unavailable.";
                _exportStatus.ForeColor = Theme.Amber;
                return;
            }
            _ended = false;
            if (_player == null) CreatePlayer(fromSeconds, autoplay: true);
            else _player.Play(fromSeconds);
            _playButton.Text = "Pause";
            _playButton.Icon = AppIcon.Stop;
        }
        finally { _startingPlayback = false; }
    }

    private void TogglePlay()
    {
        if (_cloudCachePending || _cloudCacheBusy)
        {
            SetExportStatus("The cloud clip is still being downloaded into the playback cache .", Theme.Amber);
            return;
        }
        if (_player == null)
        {
            StartPlayback(0);
            return;
        }
        if (_player.IsPlaying)
        {
            _player.Pause();
            _ended = _player.Duration > 0.05 && _player.PositionSeconds >= _player.Duration - 0.08;
        }
        else
        {
            double pos = _player.PositionSeconds;
            if (_ended || (_player.Duration > 0.05 && pos >= _player.Duration - 0.1)) pos = 0;
            _ended = false;
            _player.Play(pos);
        }
        UpdateTransport();
    }

    private void SeekTo(double seconds)
    {
        _trimTimeline.Position = seconds;
        if (_player == null) { _seekBar.Position = seconds; return; }
        _ended = false;
        _player.Seek(seconds);
        _seekBar.Position = seconds;
        UpdateTimeLabel();
        _surface.RefreshFrame();
    }

    private void RestartPlayerPreservingPosition()
    {
        bool wasPlaying = _player?.IsPlaying == true;
        double pos = _player?.PositionSeconds ?? 0;
        _player = null;
        _surface.Player = null;
        if (wasPlaying) StartPlayback(pos);
        else { CreatePlayer(pos, autoplay: false); _surface.RefreshFrame(); }
    }

    private void ApplyVolume()
    {
        int v = _volumeSlider.Value;
        _volumePctLabel.Text = v + "%";
        if (_player != null) ApplyVolumeTo(_player);
    }

    private void ApplyVolumeTo(FfmpegMediaPlayer p) => p.VolumePercent = _volumeSlider.Value;

    private void ApplyMixToPlayer()
    {
        var stems = CurrentStems();
        _player?.SetStems(stems);
    }

    private void OnTick()
    {
        if (IsDisposed || _player == null) return;
        if (_player.HasVideo) _surface.RefreshFrame();
        var now = DateTime.UtcNow;
        if ((now - _lastUiUpdate).TotalMilliseconds < 90) return;
        _lastUiUpdate = now;
        if (_player.IsPlaying)
        {
            double pos = _player.PositionSeconds;
            _seekBar.Duration = _clip.DurationSeconds > 0.01 ? _clip.DurationSeconds : _player.Duration;
            _seekBar.Position = pos;
            _trimTimeline.Position = pos;
            if (!_player.HasVideo && _clip.DurationSeconds > 0.05 && pos >= _clip.DurationSeconds - 0.05)
            {
                _player.Pause();
                _ended = true;
                UpdateTransport();
            }
        }
        else if (_playButton.Text != "Play")
        {
            _ended = true;
            UpdateTransport();
        }
        UpdateTimeLabel();
    }

    private void UpdateTransport()
    {
        bool playing = _player?.IsPlaying == true;
        _playButton.Text = playing ? "Pause" : "Play";
        _playButton.Icon = playing ? AppIcon.Stop : AppIcon.Play;
        _seekBar.Duration = _clip.DurationSeconds;
        double pos = _player?.PositionSeconds ?? _seekBar.Position;
        _seekBar.Position = pos;
        UpdateTimeLabel();
    }

    private void UpdateTimeLabel()
    {
        double dur = _clip.DurationSeconds > 0.01 ? _clip.DurationSeconds : (_player?.Duration ?? 0);
        double pos = _player?.PositionSeconds ?? 0;
        _timeLabel.Text = $"{Fmt(pos)} / {Fmt(dur)}";
    }

    private static string Fmt(double seconds)
    {
        long t = Math.Max(0, (long)Math.Round(seconds));
        return t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60}:{t % 60:00}";
    }

    // ---------------------------------------------------------------- Export / Umbenennen

    private bool IsAudioOnly => _formatBox.SelectedIndex >= 2;

    private void UpdateExportControls()
    {
        bool audioOnly = IsAudioOnly;
        bool mkv = _formatBox.SelectedIndex == 1;
        _videoBox.Visible = !audioOnly;
        _allVideoToggle.Visible = !audioOnly;
        _rangeFromBox.Visible = audioOnly;
        _rangeToBox.Visible = audioOnly;
        _allVideoToggle.Enabled = mkv && _clip.VideoTracks > 1;
        if (!mkv) _allVideoToggle.Checked = false;
        _videoBox.Enabled = _clip.VideoTracks > 1 && !_allVideoToggle.Checked;
        if (!_exporting && !string.IsNullOrWhiteSpace(_ffmpegPath) && File.Exists(_ffmpegPath))
            SetExportStatus(audioOnly
                ? "Audio only (soundboard): the selected range is cut and the enabled tracks below are mixed."
                : "Video is copied without re-encoding; the mix below is used for the audio.", Theme.TextMuted);
        _exportCard?.Invalidate();
    }

    /// <summary>Parst "12", "12.5", "0:12", "0:12.5", "1:02:03.5" → Sekunden.</summary>
    internal static bool TryParseTime(string? text, out double seconds) => TimeText.TryParse(text, out seconds);

    /// <summary>Formatiert Sekunden als m:ss bzw. m:ss.f (nur wenn nötig mit Zehntel).</summary>
    internal static string FormatTime(double seconds) => TimeText.Format(seconds);

    private void ChooseFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose destination folder for export", UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_folderBox.Text) ? _folderBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _folderBox.Text = dlg.SelectedPath;
    }

    private async Task DoExportAsync()
    {
        if (_exporting || _trimBusy) return;
        string folder = _folderBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            SetExportStatus("Please choose a destination folder.", Theme.Amber);
            return;
        }
        var tracks = _mixRows.Select(r => new ExportAudioTrack { StreamIndex = r.StreamIndex, Title = r.TrackTitle, Gain = r.Gain, Enabled = r.IsEnabled }).ToList();
        if (!tracks.Any(t => t.Enabled && t.Gain > 0.0001))
        {
            SetExportStatus("At least one audio track must be enabled.", Theme.Amber);
            return;
        }
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
        {
            SetExportStatus("FFmpeg was not found.", Theme.Red);
            return;
        }
        if (_cloudCachePending || _cloudCacheBusy)
        {
            SetExportStatus("The cloud clip is still being downloaded into the playback cache .", Theme.Amber);
            return;
        }
        if (!_source.IsAvailable)
        {
            SetExportStatus(_source.Error ?? "The clip source is not available.", Theme.Red);
            return;
        }
        if (_clip.IsCloudOnly && _source.IsRemote)
        {
            SetExportStatus("This cloud clip is not cached and could not be downloaded for export.", Theme.Red);
            return;
        }
        // Audio-Only (Soundboard): Zeitbereich prüfen, bevor der Export startet
        bool audioOnly = IsAudioOnly;
        double rangeStart = 0, rangeEnd = _clip.DurationSeconds;
        if (audioOnly)
        {
            if (!TryParseTime(_rangeFromBox.Text, out rangeStart))
            {
                SetExportStatus("Invalid start time – use seconds or m:ss (e.g. 0:05 or 12.5).", Theme.Amber);
                return;
            }
            if (!string.IsNullOrWhiteSpace(_rangeToBox.Text) && !TryParseTime(_rangeToBox.Text, out rangeEnd))
            {
                SetExportStatus("Invalid end time – use seconds or m:ss (e.g. 0:07.5).", Theme.Amber);
                return;
            }
            if (string.IsNullOrWhiteSpace(_rangeToBox.Text)) rangeEnd = _clip.DurationSeconds;
            double dur = _clip.DurationSeconds;
            if (rangeEnd <= rangeStart + 0.04)
            {
                SetExportStatus("End must be after start.", Theme.Amber);
                return;
            }
            if (dur > 0.05 && rangeEnd > dur + 0.08)
            {
                SetExportStatus($"End exceeds clip length ({FormatTime(dur)}).", Theme.Amber);
                return;
            }
            if (dur > 0.05) rangeEnd = Math.Min(rangeEnd, dur);
        }
        _exporting = true;
        _exportButton.Enabled = false;
        SetExportStatus(audioOnly ? "Exporting audio … (range is cut and mixed)" : "Exporting … (video is copied, audio is mixed)", Theme.Amber);
        try
        {
            string path;
            if (audioOnly)
            {
                var aopts = new AudioExportOptions
                {
                    OutputDirectory = folder,
                    Format = (AudioExportFormat)Math.Clamp(_formatBox.SelectedIndex - 2, 0, 4),
                    AudioTracks = tracks,
                    StartSeconds = rangeStart,
                    EndSeconds = rangeEnd,
                    BitrateKbps = 192
                };
                path = await ExportService.ExportAudioOnlyAsync(_ffmpegPath, _source.Input, ClipTitles.DisplayTitle(_clip), _clip.Id, aopts, null);
            }
            else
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
                path = await ExportService.ExportAsync(_ffmpegPath, _source.Input, _clip.Title, _clip.RecordedAtLocal, _clip.Id, opts, null);
            }
            _lastExportPath = path;
            _openFolderButton.Enabled = true;
            SetExportStatus($"Done: {Path.GetFileName(path)} ({UiFormat.FileSize(new FileInfo(path).Length)}) → {Path.GetDirectoryName(path)}", Theme.Green);
        }
        catch (Exception ex)
        {
            Log.Error("Export failed", ex);
            SetExportStatus("Export failed: " + ex.Message, Theme.Red);
        }
        finally
        {
            _exporting = false;
            _exportButton.Enabled = true;
        }
    }

    private void SetExportStatus(string text, Color color)
    {
        _exportStatus.Text = text;
        _exportStatus.ForeColor = color;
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

    private void OpenInExplorer(string path)
    {
        if (!File.Exists(path))
        {
            _host.SetToast("Clip is only in the cloud – save it to this PC first.", ToastKind.Warning, 4);
            return;
        }
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Directory.Exists(Path.GetDirectoryName(path))) Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(path)!, UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warn("Explorer could not be opened", ex); }
    }

    private async Task RenameAsync()
    {
        using var dlg = new RenameDialog(ClipTitles.IsUntitled(_clip) ? string.Empty : _clip.Title);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string newTitle = dlg.NewTitle;
        if (string.IsNullOrWhiteSpace(newTitle) || newTitle == _clip.Title) return;
        bool cloudOnly = _clip.IsCloudOnly;
        bool wasPlaying = _player?.IsPlaying == true;
        double pos = _player?.PositionSeconds ?? 0;
        if (!cloudOnly) StopAndDropPlayer();
        try
        {
            var updated = await _host.RenameClipAsync(_clip, newTitle.Trim());
            if (updated == null) return;
            _clip = updated;
            _ffmpegPath = _host.FfmpegPath;
            ResolveSource();
            UpdateHeader();
            if (cloudOnly)
            {
                SetExportStatus(_host.Settings.Cloud.Enabled ? "Rename queued for the cloud copy." : "Title updated.", Theme.Green);
            }
            else
            {
                CreatePlayer(pos, autoplay: wasPlaying);
                UpdateTransport();
                if (wasPlaying) _playButton.Text = "Pause";
                _playButton.Icon = wasPlaying ? AppIcon.Stop : AppIcon.Play;
                SetExportStatus(_host.Settings.Cloud.Enabled && _clip.IsCloud ? "Title updated (MKV tag + file name) – cloud copy is being renamed." : "Title updated (MKV tag + file name).", Theme.Green);
            }
            _nameButton.Focus();
        }
        catch (Exception ex)
        {
            Log.Error("Renaming failed", ex);
            SetExportStatus("Renaming failed: " + ex.Message, Theme.Red);
            try { if (!cloudOnly) { CreatePlayer(pos, autoplay: false); UpdateTransport(); } } catch { /* ignore */ }
        }
    }

    private void StopAndDropPlayer()
    {
        try { _player?.Stop(); } catch { /* ignore */ }
        _player?.Dispose();
        _player = null;
        _surface.Player = null;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_trimBusy) { e.Cancel = true; return; }
        try { _stripCts?.Cancel(); } catch { /* ignore */ }
        try { _cloudCacheCts?.Cancel(); } catch { /* ignore */ }
        _timer.Stop();
        _mixDebounce.Stop();
        StopAndDropPlayer();
        base.OnFormClosing(e);
        if (!e.Cancel)
        {
            _tips.Dispose();
            try { _deleteMenu.Dispose(); } catch { /* ignore */ }
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
