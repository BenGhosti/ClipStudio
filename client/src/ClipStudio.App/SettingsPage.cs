using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// Settings as one scrollable, clearly structured page – everything inline (hotkey capture, global hover-preview sound,
/// storage & index tools, clip sound, overlay, ClipStudio Cloud, about & license), no sub-windows.
/// </summary>
internal sealed class SettingsPage : Panel
{
    private sealed class DrawCard : RoundedPanel
    {
        public string Title = string.Empty;
        public Action<Graphics, DrawCard>? Body;
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            TextRenderer.DrawText(g, Title, Theme.FontSection, new Rectangle(Theme.S(this, 18), Theme.S(this, 14), Width - Theme.S(this, 36), Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
            Body?.Invoke(g, this);
        }
    }

    private readonly MainForm _host;
    private readonly Panel _content;
    private readonly Label _navTitle;
    private readonly FlatButton[] _navButtons;
    private int _section;
    private int _contentHeight;
    private bool _layingOut;

    private static readonly string[] SectionNames = ["General", "Preview & Microphone", "Library & Storage", "Sound & Overlay", "ClipStudio Cloud", "About & License"];
    private static readonly AppIcon[] SectionIcons = [AppIcon.Refresh, AppIcon.Mic, AppIcon.Folder, AppIcon.MusicNote, AppIcon.Waveform, AppIcon.Tag];

    // Cards
    private readonly DrawCard _generalCard, _previewCard, _storageCard, _analyzerCard, _soundCard, _overlayCard, _cloudCard, _aboutCard;

    // General / hotkey / encoders
    private readonly HotkeyCaptureBox _hotkeyBox;
    private readonly FlatButton _hotkeyReset, _encoderTest;
    private readonly ToggleSwitch _autostartToggle, _autoUpdateToggle;

    // Preview & microphone
    private readonly ToggleSwitch _previewSoundToggle, _micGateToggle;
    private readonly DropdownBox _previewDelayBox;
    private readonly GainSlider _previewVolumeSlider, _gateSlider;
    private readonly Label _previewVolumePct, _gateValueLabel, _micTestLabel;
    private readonly FlatButton _micLiveButton, _micClapButton;
    private readonly MicLevelBar _micLevelBar;
    private readonly System.Windows.Forms.Timer _micTestTimer = new() { Interval = 45 };
    private MicLevelMonitor? _micMonitor;
    private bool _micLive, _clapMeasuring, _micBusy;
    private int _clapTestId;

    // Storage analyzer
    private readonly AnalyzerList _analyzerList;
    private readonly Label _analyzerSummary, _analyzerStatus;
    private readonly FlatButton _analyzerScanButton;
    private bool _analyzerBusy, _analyzerScanned;
    private readonly Label _encoderStatus;
    private string _ffmpegText = string.Empty;
    private Color _ffmpegColor = Theme.TextMuted;

    // Storage & library
    private readonly TextBox _pathBox;
    private readonly FlatButton _browseButton, _useButton, _moveButton, _rebuildButton, _clearCacheButton, _openFolderButton;
    private readonly Label _storageStatus;
    private bool _storageBusy;
    private string _storageStatsText = string.Empty;

    // Clip sound
    private readonly ToggleSwitch _soundToggle;
    private readonly GainSlider _soundVolume;
    private readonly FlatButton _soundPreview, _soundChoose, _soundDefault;
    private string _soundFileText = "Built-in sound: soft pop";
    private Color _soundFileColor = Theme.TextMuted;

    // Overlay
    private readonly ToggleSwitch _overlayToggle;
    private readonly TextBox _overlayTextBox;
    private readonly FlatButton _overlayPreview;

    // Cloud
    private readonly ToggleSwitch _cloudEnable, _cloudPreferLan, _cloudLanUploads, _cloudAutoUpload, _cloudOnlyLan, _cloudShowToken;
    private readonly TextBox _cloudPublicUrl, _cloudLanUrl, _cloudToken, _cloudDeviceName, _cloudDays, _cloudMaxGb, _cloudCacheGb;
    private readonly DropdownBox _cloudRetention;
    private readonly FlatButton _cloudTest, _cloudSave, _cloudUploadAll, _cloudFreeUp, _cloudClearCache, _cloudRetry, _cloudPauseQueue, _cloudClearFailed;
    private readonly Label _cloudConnStatus, _cloudError;
    private readonly CloudQueueView _cloudQueueView;
    private bool _cloudLoading, _cloudBusy;
    private string _cloudConnText = string.Empty;
    private Color _cloudConnColor = Theme.TextMuted;

    // About & license
    private readonly PictureBox _aboutLogo;
    private readonly Label _aboutTitle, _aboutVersion, _aboutCredit, _aboutCopyright;
    private readonly LinkLabel _aboutInstagram;
    private readonly TextBox _aboutLicense;
    private readonly Label _updateLabel;
    private readonly FlatButton _updateButton;
    private bool _updateBusy;

    public SettingsPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        AutoScroll = false;
        _content = new Panel { BackColor = Theme.Bg, Location = new Point(0, 0), AutoScroll = true };
        _content.ClientSizeChanged += (_, _) => { if (!_layingOut && _navButtons != null) LayoutCards(); };
        Controls.Add(_content);

        _navTitle = new Label { Text = "SETTINGS", BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSection, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        Controls.Add(_navTitle);
        _navButtons = new FlatButton[SectionNames.Length];
        for (int i = 0; i < _navButtons.Length; i++)
        {
            int idx = i;
            var nb = new FlatButton
            {
                Text = SectionNames[i], Icon = SectionIcons[i], IconSize = 14, Style = ButtonStyle.Ghost,
                Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButtonSmall
            };
            nb.Click += (_, _) => SetSection(idx);
            _navButtons[i] = nb;
            Controls.Add(nb);
        }
        _section = 0;

        _generalCard = MakeCard("GENERAL · HOTKEY · UPDATES", PaintGeneralCard);
        _previewCard = MakeCard("PREVIEW & MICROPHONE", PaintPreviewCard);
        _storageCard = MakeCard("LIBRARY & STORAGE", PaintStorageCard);
        _analyzerCard = MakeCard("STORAGE ANALYZER", PaintAnalyzerCard);
        _soundCard = MakeCard("CLIP SOUND", PaintSoundCard);
        _overlayCard = MakeCard("OVERLAY", PaintOverlayCard);
        _cloudCard = MakeCard("CLIPSTUDIO CLOUD (PC + CLOUD LIBRARY)", PaintCloudCard);
        _aboutCard = MakeCard("ABOUT & LICENSE", PaintAboutCard);
        _content.Controls.AddRange([_generalCard, _previewCard, _storageCard, _analyzerCard, _soundCard, _overlayCard, _cloudCard, _aboutCard]);

        // ---------- General / hotkey / preview sound ----------
        _hotkeyBox = new HotkeyCaptureBox();
        _hotkeyBox.HotkeyCaptured += OnHotkeyCaptured;
        _generalCard.Controls.Add(_hotkeyBox);
        _hotkeyReset = new FlatButton { Text = "Reset to F9", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _hotkeyReset.Click += (_, _) =>
        {
            _host.TryUpdateHotkey(0, 0x78);
            _hotkeyBox.SetHotkey(_host.Settings.HotkeyModifiers, _host.Settings.HotkeyKey);
        };
        _generalCard.Controls.Add(_hotkeyReset);
        _autostartToggle = new ToggleSwitch { BackColor = Theme.Card };
        _autostartToggle.CheckedChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.AutostartWithWindows = _autostartToggle.Checked;
            MainForm.ApplyAutostart(_autostartToggle.Checked);
            _host.MarkSettingsDirty();
            _generalCard.Invalidate();
        };
        _generalCard.Controls.Add(_autostartToggle);
        _autoUpdateToggle = new ToggleSwitch { BackColor = Theme.Card };
        _autoUpdateToggle.CheckedChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.AutoUpdateEnabled = _autoUpdateToggle.Checked;
            _host.MarkSettingsDirty();
            _generalCard.Invalidate();
        };
        _generalCard.Controls.Add(_autoUpdateToggle);
        _encoderTest = MakeButton("Test encoders again", AppIcon.Refresh, ButtonStyle.Dark);
        _encoderTest.Click += async (_, _) => await TestEncodersAsync();
        _generalCard.Controls.Add(_encoderTest);
        _encoderStatus = MakeCardLabel(Theme.FontTiny, Theme.TextDim);
        _encoderStatus.AutoEllipsis = false;
        _encoderStatus.Text = "Tests AMF/NVENC/QSV and software encoders.";
        _generalCard.Controls.Add(_encoderStatus);

        // ---------- Preview & microphone ----------
        _previewSoundToggle = new ToggleSwitch { BackColor = Theme.Card };
        _previewSoundToggle.CheckedChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.PreviewSoundEnabled = _previewSoundToggle.Checked;
            _host.MarkSettingsDirty();
            _previewCard.Invalidate();
        };
        _previewCard.Controls.Add(_previewSoundToggle);
        _micGateToggle = new ToggleSwitch { BackColor = Theme.Card };
        _micGateToggle.CheckedChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.MicNoiseGateEnabled = _micGateToggle.Checked;
            _host.MarkSettingsDirty();
            _previewCard.Invalidate();
        };
        _previewCard.Controls.Add(_micGateToggle);
        _previewDelayBox = new DropdownBox { BackColor = Theme.Card };
        _previewDelayBox.SetItems(["Instant – 0.15 s", "Fast – 0.3 s", "Normal – 0.5 s", "Relaxed – 0.9 s"], 1);
        _previewDelayBox.SelectedIndexChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.PreviewHoverDelayMs = PreviewDelayFromIndex(_previewDelayBox.SelectedIndex);
            _host.MarkSettingsDirty();
        };
        _previewCard.Controls.Add(_previewDelayBox);
        _previewVolumeSlider = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Accent, Minimum = 0, Maximum = 100 };
        _previewVolumeSlider.ValueChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.PreviewSoundVolume = _previewVolumeSlider.Value;
            _host.MarkSettingsDirty();
            if (_previewVolumePct != null) _previewVolumePct.Text = _previewVolumeSlider.Value + "%";
        };
        _previewCard.Controls.Add(_previewVolumeSlider);
        _previewVolumePct = new Label { BackColor = Theme.Card, ForeColor = Theme.TextMuted, Font = Theme.FontLabel, TextAlign = ContentAlignment.MiddleRight, Text = "100%" };
        _previewCard.Controls.Add(_previewVolumePct);
        _gateSlider = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Accent, Minimum = -70, Maximum = -5 };
        _gateSlider.SetValueSilent(-42);
        _gateSlider.ValueChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            int db = Math.Clamp(_gateSlider.Value, -70, -5);
            _host.Settings.MicNoiseGateThresholdDb = db;
            _host.MarkSettingsDirty();
            if (_gateValueLabel != null) _gateValueLabel.Text = db + " dB";
            if (_micLevelBar != null) _micLevelBar.ThresholdDb = db;
        };
        _previewCard.Controls.Add(_gateSlider);
        _gateValueLabel = new Label { BackColor = Theme.Card, ForeColor = Theme.TextMuted, Font = Theme.FontLabel, TextAlign = ContentAlignment.MiddleRight, Text = "-42 dB" };
        _previewCard.Controls.Add(_gateValueLabel);
        _micLiveButton = MakeButton("Live test", AppIcon.Mic, ButtonStyle.Dark);
        _micLiveButton.Click += async (_, _) => await ToggleMicLiveTestAsync();
        _micClapButton = MakeButton("Clap test", AppIcon.Waveform, ButtonStyle.Dark);
        _micClapButton.Click += async (_, _) => await RunClapTestAsync();
        _micTestLabel = MakeCardLabel(Theme.FontTiny, Theme.TextDim);
        _micTestLabel.AutoEllipsis = true;
        _micTestLabel.Text = "Start Live test or Clap test – nothing is recorded.";
        _micLevelBar = new MicLevelBar { BackColor = Theme.Card, ThresholdDb = -42 };
        _previewCard.Controls.AddRange([_micLiveButton, _micClapButton, _micTestLabel, _micLevelBar]);
        _micTestTimer.Tick += (_, _) => OnMicTestTick();

        // ---------- Library & storage (inline storage manager + rebuild index) ----------
        _pathBox = new TextBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase };
        _storageCard.Controls.Add(_pathBox);
        _browseButton = MakeButton("Browse…", AppIcon.Folder, ButtonStyle.Dark);
        _browseButton.Click += (_, _) => BrowseDataFolder();
        _storageCard.Controls.Add(_browseButton);
        _useButton = MakeButton("Use folder & rebuild index", AppIcon.Check, ButtonStyle.Dark);
        _useButton.Click += async (_, _) => await UseFolderAsync();
        _storageCard.Controls.Add(_useButton);
        _moveButton = MakeButton("Move all data here", AppIcon.Folder, ButtonStyle.Primary);
        _moveButton.Click += async (_, _) => await MoveAllDataAsync();
        _storageCard.Controls.Add(_moveButton);
        _rebuildButton = MakeButton("Rebuild index from MKVs", AppIcon.Refresh, ButtonStyle.Dark);
        _rebuildButton.Click += async (_, _) => await RebuildIndexAsync();
        _storageCard.Controls.Add(_rebuildButton);
        _clearCacheButton = MakeButton("Clear cache", AppIcon.Refresh, ButtonStyle.Dark);
        _clearCacheButton.Click += (_, _) => ClearCache();
        _storageCard.Controls.Add(_clearCacheButton);
        _openFolderButton = MakeButton("Open data folder", AppIcon.External, ButtonStyle.Dark);
        _openFolderButton.Click += (_, _) => OpenDataFolder();
        _storageCard.Controls.Add(_openFolderButton);
        _storageStatus = new Label { BackColor = Theme.Card, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, UseMnemonic = false, Text = "Ready." };
        _storageCard.Controls.Add(_storageStatus);

        // ---------- Storage analyzer (largest clips + duplicates) ----------
        _analyzerSummary = new Label { BackColor = Theme.Card, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = false, UseMnemonic = false, Text = "Scans the library for the largest clips and duplicate files." };
        _analyzerCard.Controls.Add(_analyzerSummary);
        _analyzerScanButton = MakeButton("Scan again", AppIcon.Refresh, ButtonStyle.Dark);
        _analyzerScanButton.Click += async (_, _) => await ScanAnalyzerAsync();
        _analyzerCard.Controls.Add(_analyzerScanButton);
        _analyzerList = new AnalyzerList { BackColor = Theme.Card };
        _analyzerList.RevealRequested += clip => RevealClip(clip);
        _analyzerList.DeleteRequested += clip => DeleteAnalyzerClip(clip);
        _analyzerCard.Controls.Add(_analyzerList);
        _analyzerStatus = new Label { BackColor = Theme.Card, ForeColor = Theme.TextDim, Font = Theme.FontTiny, AutoEllipsis = true, UseMnemonic = false, Text = "The list shows the 10 largest local clips. Duplicate checks hash only files with the same size." };
        _analyzerCard.Controls.Add(_analyzerStatus);

        // ---------- Clip sound ----------
        _soundToggle = new ToggleSwitch { BackColor = Theme.Card };
        _soundToggle.CheckedChanged += (_, _) => { if (_cloudLoading) return; _host.Settings.ClipSoundEnabled = _soundToggle.Checked; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        _soundCard.Controls.Add(_soundToggle);
        _soundVolume = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Accent, Minimum = 0, Maximum = 100 };
        _soundVolume.ValueChanged += (_, _) => { if (_cloudLoading) return; _host.Settings.ClipSoundVolume = _soundVolume.Value; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        _soundCard.Controls.Add(_soundVolume);
        _soundPreview = MakeButton("Play", AppIcon.Play, ButtonStyle.Dark);
        _soundPreview.Click += (_, _) => PreviewClipSound();
        _soundChoose = MakeButton("Choose file…", AppIcon.Folder, ButtonStyle.Dark);
        _soundChoose.Click += (_, _) => ChooseSoundFile();
        _soundDefault = MakeButton("Default", AppIcon.Refresh, ButtonStyle.Dark);
        _soundDefault.Click += (_, _) => { _host.Settings.ClipSoundPath = string.Empty; _host.MarkSettingsDirty(); RefreshSoundFileText(); _soundCard.Invalidate(); };
        _soundCard.Controls.AddRange([_soundPreview, _soundChoose, _soundDefault]);

        // ---------- Overlay ----------
        _overlayToggle = new ToggleSwitch { BackColor = Theme.Card };
        _overlayToggle.CheckedChanged += (_, _) => { if (_cloudLoading) return; _host.Settings.OverlayEnabled = _overlayToggle.Checked; _host.MarkSettingsDirty(); _overlayCard.Invalidate(); };
        _overlayCard.Controls.Add(_overlayToggle);
        _overlayTextBox = new TextBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase, MaxLength = 40 };
        _overlayTextBox.TextChanged += (_, _) => { if (_cloudLoading) return; _host.Settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox.Text) ? "Clipped!" : _overlayTextBox.Text.Trim(); _host.MarkSettingsDirty(); };
        _overlayCard.Controls.Add(_overlayTextBox);
        _overlayPreview = MakeButton("Preview", AppIcon.Play, ButtonStyle.Dark);
        _overlayPreview.Click += (_, _) => { _host.Settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox.Text) ? "Clipped!" : _overlayTextBox.Text.Trim(); _host.ShowOverlay(); };
        _overlayCard.Controls.Add(_overlayPreview);

        // ---------- ClipStudio Cloud (inline, previously a separate dialog) ----------
        _cloudEnable = MakeToggle();
        _cloudPreferLan = MakeToggle();
        _cloudLanUploads = MakeToggle();
        _cloudAutoUpload = MakeToggle();
        _cloudOnlyLan = MakeToggle();
        _cloudShowToken = MakeToggle();
        _cloudShowToken.CheckedChanged += (_, _) => { if (_cloudToken != null) _cloudToken.PasswordChar = _cloudShowToken.Checked ? '\0' : '●'; };
        _cloudPublicUrl = MakeTextBox();
        _cloudLanUrl = MakeTextBox();
        _cloudToken = MakeTextBox();
        _cloudToken.PasswordChar = '●';
        _cloudToken.MaxLength = 200;
        _cloudDeviceName = MakeTextBox();
        _cloudDeviceName.MaxLength = 80;
        _cloudDays = MakeTextBox();
        _cloudDays.MaxLength = 5;
        _cloudMaxGb = MakeTextBox();
        _cloudMaxGb.MaxLength = 6;
        _cloudCacheGb = MakeTextBox();
        _cloudCacheGb.MaxLength = 6;
        _cloudRetention = new DropdownBox { BackColor = Theme.Card };
        _cloudRetention.SetItems(["Keep everything", "Keep last N days", "Keep up to N GB", "Cloud only (evict after verified upload)"], 0);
        _cloudTest = MakeButton("Test connection", AppIcon.Refresh, ButtonStyle.Dark);
        _cloudTest.Click += async (_, _) => await TestCloudConnectionAsync();
        _cloudSave = MakeButton("Save cloud settings", AppIcon.Check, ButtonStyle.Primary);
        _cloudSave.Click += (_, _) => SaveCloudSettings();
        _cloudUploadAll = MakeButton("Upload all local clips", AppIcon.Save, ButtonStyle.Dark);
        _cloudUploadAll.Click += (_, _) => UploadAllLocalClips();
        _cloudFreeUp = MakeButton("Free up local space…", AppIcon.Folder, ButtonStyle.Dark);
        _cloudFreeUp.Click += async (_, _) => await FreeUpLocalSpaceAsync();
        _cloudClearCache = MakeButton("Clear playback cache", AppIcon.Refresh, ButtonStyle.Dark);
        _cloudClearCache.Click += (_, _) => ClearPlaybackCache();
        _cloudRetry = MakeButton("Retry queue now", AppIcon.Refresh, ButtonStyle.Dark);
        _cloudRetry.Click += (_, _) => RetryCloudQueue();
        _cloudPauseQueue = MakeButton("Pause queue", AppIcon.Stop, ButtonStyle.Dark);
        _cloudPauseQueue.Click += (_, _) => ToggleCloudQueuePause();
        _cloudClearFailed = MakeButton("Clear failed uploads", AppIcon.Trash, ButtonStyle.Dark);
        _cloudClearFailed.Click += (_, _) => ClearFailedCloudUploads();
        _cloudConnStatus = MakeCardLabel(Theme.FontSmall, Theme.TextMuted);
        _cloudQueueView = new CloudQueueView { BackColor = Theme.Card };
        _cloudError = MakeCardLabel(Theme.FontSmall, Theme.Red);
        _cloudCard.Controls.AddRange([
            _cloudEnable, _cloudPreferLan, _cloudLanUploads, _cloudAutoUpload, _cloudOnlyLan, _cloudShowToken,
            _cloudPublicUrl, _cloudLanUrl, _cloudToken, _cloudDeviceName, _cloudDays, _cloudMaxGb, _cloudCacheGb, _cloudRetention,
            _cloudTest, _cloudSave, _cloudUploadAll, _cloudFreeUp, _cloudClearCache, _cloudRetry, _cloudPauseQueue, _cloudClearFailed,
            _cloudConnStatus, _cloudQueueView, _cloudError
        ]);

        // ---------- About & license ----------
        // Vector logo drawn with the same Theme.DrawLogo as the app header – crisp at every DPI, no white image box.
        _aboutLogo = new PictureBox { BackColor = Theme.Card, SizeMode = PictureBoxSizeMode.Normal, TabStop = false };
        _aboutLogo.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.DrawLogo(e.Graphics, new RectangleF(0, 0, _aboutLogo.Width, _aboutLogo.Height));
        };
        _aboutCard.Controls.Add(_aboutLogo);
        _aboutTitle = MakeCardLabel(Theme.FontTitle, Theme.Text);
        _aboutTitle.Text = "ClipStudio";
        _aboutVersion = MakeCardLabel(Theme.FontSmall, Theme.TextMuted);
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        _aboutVersion.Text = "Version " + (ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "2.3.0");
        _aboutCredit = MakeCardLabel(Theme.FontLabel, Theme.Accent);
        _aboutCredit.Text = "by Ben_Ghosti";
        _aboutCopyright = MakeCardLabel(Theme.FontTiny, Theme.TextDim);
        _aboutCopyright.Text = "© 2026 BenGhosti · All rights reserved";
        _aboutInstagram = new LinkLabel
        {
            Text = "@ben_ghosti on Instagram", Font = Theme.FontSmall, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover,
            VisitedLinkColor = Theme.Accent, BackColor = Theme.Card, AutoSize = true, LinkBehavior = LinkBehavior.HoverUnderline
        };
        _aboutInstagram.LinkClicked += (_, _) => { try { Process.Start(new ProcessStartInfo("https://instagram.com/ben_ghosti") { UseShellExecute = true }); } catch (Exception ex) { Log.Warn("Instagram link could not be opened", ex); } };
        _aboutLicense = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Input, ForeColor = Theme.TextMuted,
            BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall, WordWrap = true, TabStop = false
        };
        Theme.ApplyDarkScrollbars(_aboutLicense);
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClipStudio.App.LICENSE.txt");
            if (stream != null) using (var reader = new StreamReader(stream)) _aboutLicense.Text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        }
        catch { /* fallback below */ }
        if (_aboutLicense.TextLength == 0) _aboutLicense.Text = "ClipStudio License – Copyright (c) 2026 BenGhosti. All rights reserved.";
        _updateLabel = MakeCardLabel(Theme.FontSmall, Theme.TextMuted);
        _updateLabel.AutoEllipsis = false;
        _updateLabel.Text = "Updates: not checked yet.";
        _updateButton = MakeButton("Check for updates", AppIcon.Refresh, ButtonStyle.Dark);
        _updateButton.Click += async (_, _) => await OnUpdateButtonClickAsync();
        _aboutCard.Controls.AddRange([_aboutTitle, _aboutVersion, _aboutCredit, _aboutCopyright, _aboutInstagram, _aboutLicense, _updateLabel, _updateButton]);

        WireWheel(_content);
        RefreshFromSettings();
    }

    private void WireWheel(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            child.MouseWheel += OnChildMouseWheel;
            WireWheel(child);
        }
    }

    private void OnChildMouseWheel(object? sender, MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs h) h.Handled = true;
        int max = Math.Max(0, _contentHeight - _content.ClientSize.Height);
        int current = Math.Max(0, -_content.AutoScrollPosition.Y);
        int target = Math.Clamp(current - e.Delta, 0, max);
        if (target != current) _content.AutoScrollPosition = new Point(0, target);
    }

    private void SetSection(int index)
    {
        index = Math.Clamp(index, 0, SectionNames.Length - 1);
        if (index == _section) return;
        if (_section == 1) StopMicTest();
        _section = index;
        for (int i = 0; i < _navButtons.Length; i++)
        {
            bool active = i == _section;
            _navButtons[i].Style = active ? ButtonStyle.Primary : ButtonStyle.Ghost;
            _navButtons[i].AccentOverride = active ? Theme.Accent : null;
            _navButtons[i].ForegroundOverride = active ? Theme.OnAccent : null;
            _navButtons[i].Invalidate();
        }
        _content.AutoScrollPosition = Point.Empty;
        LayoutCards();
        _content.Invalidate();
        if (_section == 2 && !_analyzerScanned && !_analyzerBusy) _ = ScanAnalyzerAsync();
    }

    private void InvalidateSectionNav()
    {
        for (int i = 0; i < _navButtons.Length; i++)
        {
            bool active = i == _section;
            _navButtons[i].Style = active ? ButtonStyle.Primary : ButtonStyle.Ghost;
            _navButtons[i].AccentOverride = active ? Theme.Accent : null;
            _navButtons[i].ForegroundOverride = active ? Theme.OnAccent : null;
            _navButtons[i].Invalidate();
        }
    }

    private static DrawCard MakeCard(string title, Action<Graphics, DrawCard> body) => new()
    {
        Title = title, Body = body, FillColor = Theme.Card, BorderColor = Theme.BorderSoft, Radius = 16, BackColor = Theme.Bg
    };

    private static ToggleSwitch MakeToggle() => new() { BackColor = Theme.Card };

    private static TextBox MakeTextBox() => new()
    {
        BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase
    };

    private static FlatButton MakeButton(string text, AppIcon icon, ButtonStyle style) => new()
    {
        Text = text, Icon = icon, IconSize = 13, Style = style, AccentOverride = style == ButtonStyle.Primary ? Theme.Accent : null,
        Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall
    };

    private static Label MakeCardLabel(Font font, Color color) => new()
    {
        BackColor = Theme.Card, ForeColor = color, Font = font, AutoSize = false, AutoEllipsis = true, UseMnemonic = false
    };

    private static void DrawText(Graphics g, DrawCard c, string text, int x, int y, int w, int h, Color color, Font? font = null, TextFormatFlags? flags = null)
    {
        TextRenderer.DrawText(g, text, font ?? Theme.FontSmall, new Rectangle(Theme.S(c, x), Theme.S(c, y), Theme.S(c, w), Theme.S(c, h)), color,
            flags ?? (TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis));
    }

    // ------------------------------------------------------------------ Layout

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_content is null || _generalCard is null || _aboutCard is null || _layingOut) return;
        _layingOut = true;
        try
        {
            int navW = Theme.S(this, 214);
            int navPad = Theme.S(this, 14);
            _navTitle.Bounds = new Rectangle(navPad + Theme.S(this, 4), Theme.S(this, 10), navW - navPad * 2, Theme.S(this, 18));
            int ny = Theme.S(this, 38), nh = Theme.S(this, 38), ngap = Theme.S(this, 6);
            for (int i = 0; i < _navButtons.Length; i++)
                _navButtons[i].Bounds = new Rectangle(navPad, ny + i * (nh + ngap), navW - navPad * 2, nh);
            _content.Bounds = new Rectangle(navW, 0, Math.Max(Theme.S(this, 520), Width - navW), Math.Max(Theme.S(this, 200), Height));
            InvalidateSectionNav();
            LayoutCards();
        }
        finally { _layingOut = false; }
    }

    private void LayoutCards()
    {
        if (_hotkeyBox is null || _aboutLicense is null || _cloudSave is null || _storageStatus is null) return;
        _layingOut = true;
        try
        {
            var visibleCards = _section switch
            {
                0 => new[] { _generalCard },
                1 => new[] { _previewCard },
                2 => new[] { _storageCard, _analyzerCard },
                3 => new[] { _soundCard, _overlayCard },
                4 => new[] { _cloudCard },
                _ => new[] { _aboutCard }
            };
            int heightsFor(int i) => visibleCards[i] switch
            {
                var x when ReferenceEquals(x, _generalCard) => 232,
                var x when ReferenceEquals(x, _previewCard) => 330,
                var x when ReferenceEquals(x, _storageCard) => 232,
                var x when ReferenceEquals(x, _analyzerCard) => 440,
                var x when ReferenceEquals(x, _soundCard) => 180,
                var x when ReferenceEquals(x, _overlayCard) => 146,
                var x when ReferenceEquals(x, _cloudCard) => 540,
                _ => 286
            };
            int contentAvail = Math.Max(Theme.S(this, 440), _content.ClientSize.Width - Theme.S(this, 28));
            int cardW = Math.Max(Theme.S(this, 400), contentAvail - Theme.S(this, 28));
            int pad = Theme.S(this, 16), gap = Theme.S(this, 14), y = Theme.S(this, 12);
            foreach (var card in new[] { _generalCard, _previewCard, _storageCard, _analyzerCard, _soundCard, _overlayCard, _cloudCard, _aboutCard })
                card.Visible = visibleCards.Contains(card);
            for (int i = 0; i < visibleCards.Length; i++)
            {
                var card = visibleCards[i];
                card.Bounds = new Rectangle(pad, y, cardW, Theme.S(this, heightsFor(i)));
                y += card.Height + gap;
            }
            _contentHeight = y + Theme.S(this, 8);
            _content.AutoScrollMinSize = new Size(0, _contentHeight);
            LayoutCardControls();
        }
        finally { _layingOut = false; }
    }

    private void LayoutCardControls()
    {
        // General
        var c = _generalCard;
        int cw = c.Width;
        int half = (cw - Theme.S(this, 36) - Theme.S(this, 24)) / 2;
        int lx = Theme.S(this, 18), rx = lx + half + Theme.S(this, 24);
        _hotkeyBox.Bounds = new Rectangle(lx, Theme.S(this, 64), Math.Min(Theme.S(this, 260), half - Theme.S(this, 118)), Theme.S(this, 36));
        _hotkeyReset.Bounds = new Rectangle(_hotkeyBox.Right + Theme.S(this, 8), Theme.S(this, 64), Theme.S(this, 110), Theme.S(this, 36));
        _autostartToggle.Bounds = new Rectangle(rx, Theme.S(this, 48), Theme.S(this, 36), Theme.S(this, 20));
        _autoUpdateToggle.Bounds = new Rectangle(rx, Theme.S(this, 86), Theme.S(this, 36), Theme.S(this, 20));
        _encoderTest.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 180), Theme.S(this, 168), Theme.S(this, 32));
        _encoderStatus.Bounds = new Rectangle(Theme.S(this, 196), Theme.S(this, 176), cw - Theme.S(this, 36) - Theme.S(this, 178), Theme.S(this, 40));

        // Preview & microphone
        c = _previewCard; cw = c.Width;
        int pInner = cw - Theme.S(this, 36);
        int pCol = (pInner - Theme.S(this, 24)) / 2;
        lx = Theme.S(this, 18); rx = lx + pCol + Theme.S(this, 24);
        _previewSoundToggle.Bounds = new Rectangle(lx, Theme.S(this, 48), Theme.S(this, 36), Theme.S(this, 20));
        _micGateToggle.Bounds = new Rectangle(lx, Theme.S(this, 88), Theme.S(this, 36), Theme.S(this, 20));
        _previewDelayBox.Bounds = new Rectangle(rx, Theme.S(this, 64), Math.Min(Theme.S(this, 190), pCol), Theme.S(this, 30));
        _previewVolumeSlider.Bounds = new Rectangle(rx, Theme.S(this, 126), Math.Max(Theme.S(this, 80), pCol - Theme.S(this, 56)), Theme.S(this, 22));
        _previewVolumePct.Bounds = new Rectangle(rx + pCol - Theme.S(this, 46), Theme.S(this, 126), Theme.S(this, 44), Theme.S(this, 22));
        _gateSlider.Bounds = new Rectangle(lx, Theme.S(this, 148), Math.Max(Theme.S(this, 80), pCol - Theme.S(this, 62)), Theme.S(this, 22));
        _gateValueLabel.Bounds = new Rectangle(lx + pCol - Theme.S(this, 56), Theme.S(this, 148), Theme.S(this, 54), Theme.S(this, 22));
        int testBtnW = Math.Min(Theme.S(this, 104), (pCol - Theme.S(this, 8)) / 2);
        _micLiveButton.Bounds = new Rectangle(rx, Theme.S(this, 178), testBtnW, Theme.S(this, 30));
        _micClapButton.Bounds = new Rectangle(rx + testBtnW + Theme.S(this, 8), Theme.S(this, 178), testBtnW, Theme.S(this, 30));
        _micTestLabel.Bounds = new Rectangle(rx, Theme.S(this, 214), pCol, Theme.S(this, 18));
        _micLevelBar.Bounds = new Rectangle(rx, Theme.S(this, 238), pCol, Theme.S(this, 22));

        // Storage analyzer
        c = _analyzerCard; cw = c.Width;
        _analyzerSummary.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 38), cw - Theme.S(this, 36) - Theme.S(this, 128), Theme.S(this, 38));
        _analyzerScanButton.Bounds = new Rectangle(cw - Theme.S(this, 18) - Theme.S(this, 116), Theme.S(this, 36), Theme.S(this, 116), Theme.S(this, 30));
        _analyzerList.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 82), cw - Theme.S(this, 36), Theme.S(this, 322));
        _analyzerStatus.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 410), cw - Theme.S(this, 36), Theme.S(this, 20));

        // Storage
        c = _storageCard; cw = c.Width;
        _pathBox.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 90), cw - Theme.S(this, 36) - Theme.S(this, 114), Theme.S(this, 30));
        _browseButton.Bounds = new Rectangle(cw - Theme.S(this, 18) - Theme.S(this, 104), Theme.S(this, 90), Theme.S(this, 104), Theme.S(this, 30));
        int by = Theme.S(this, 134), bh = Theme.S(this, 32);
        int x = Theme.S(this, 18);
        rect(_useButton, 196); rect(_moveButton, 164); rect(_rebuildButton, 190); rect(_clearCacheButton, 120); rect(_openFolderButton, 136);
        void rect(FlatButton b, int w) { b.Bounds = new Rectangle(x, by, Theme.S(this, w), bh); x += Theme.S(this, w) + Theme.S(this, 8); }
        _storageStatus.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 188), cw - Theme.S(this, 36), Theme.S(this, 32));

        // Sound
        c = _soundCard; cw = c.Width;
        _soundToggle.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 48), Theme.S(this, 36), Theme.S(this, 20));
        int volX = Theme.S(this, 86), pctW = Theme.S(this, 60);
        _soundVolume.Bounds = new Rectangle(volX, Theme.S(this, 104), Math.Max(Theme.S(this, 80), cw - volX - Theme.S(this, 18) - pctW), Theme.S(this, 22));
        _soundPreview.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 134), Theme.S(this, 92), Theme.S(this, 32));
        _soundChoose.Bounds = new Rectangle(Theme.S(this, 118), Theme.S(this, 134), Theme.S(this, 130), Theme.S(this, 32));
        _soundDefault.Bounds = new Rectangle(Theme.S(this, 256), Theme.S(this, 134), Theme.S(this, 92), Theme.S(this, 32));

        // Overlay
        c = _overlayCard; cw = c.Width;
        _overlayToggle.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 48), Theme.S(this, 36), Theme.S(this, 20));
        _overlayPreview.Bounds = new Rectangle(cw - Theme.S(this, 18) - Theme.S(this, 104), Theme.S(this, 80), Theme.S(this, 104), Theme.S(this, 30));
        _overlayTextBox.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 80), Math.Max(Theme.S(this, 120), _overlayPreview.Left - Theme.S(this, 10) - Theme.S(this, 18)), Theme.S(this, 30));

        // Cloud
        c = _cloudCard; cw = c.Width;
        int inner = cw - Theme.S(this, 36);
        int colW = (inner - Theme.S(this, 24)) / 2;
        lx = Theme.S(this, 18); rx = lx + colW + Theme.S(this, 24);
        _cloudEnable.Bounds = new Rectangle(lx, Theme.S(this, 48), Theme.S(this, 36), Theme.S(this, 20));
        _cloudPublicUrl.Bounds = new Rectangle(lx, Theme.S(this, 98), colW, Theme.S(this, 28));
        _cloudLanUrl.Bounds = new Rectangle(lx, Theme.S(this, 150), colW, Theme.S(this, 28));
        _cloudPreferLan.Bounds = new Rectangle(lx, Theme.S(this, 190), Theme.S(this, 36), Theme.S(this, 20));
        _cloudLanUploads.Bounds = new Rectangle(lx, Theme.S(this, 216), Theme.S(this, 36), Theme.S(this, 20));
        _cloudAutoUpload.Bounds = new Rectangle(lx, Theme.S(this, 242), Theme.S(this, 36), Theme.S(this, 20));
        _cloudOnlyLan.Bounds = new Rectangle(lx, Theme.S(this, 268), Theme.S(this, 36), Theme.S(this, 20));
        _cloudToken.Bounds = new Rectangle(lx, Theme.S(this, 316), colW - Theme.S(this, 94), Theme.S(this, 28));
        _cloudShowToken.Bounds = new Rectangle(lx + colW - Theme.S(this, 44), Theme.S(this, 320), Theme.S(this, 36), Theme.S(this, 20));
        _cloudDeviceName.Bounds = new Rectangle(lx, Theme.S(this, 368), colW, Theme.S(this, 28));
        _cloudTest.Bounds = new Rectangle(lx, Theme.S(this, 408), Theme.S(this, 150), Theme.S(this, 32));
        _cloudConnStatus.Bounds = new Rectangle(lx, Theme.S(this, 446), colW, Theme.S(this, 34));

        _cloudRetention.Bounds = new Rectangle(rx, Theme.S(this, 64), colW, Theme.S(this, 30));
        int fw = (colW - Theme.S(this, 16)) / 3;
        _cloudDays.Bounds = new Rectangle(rx, Theme.S(this, 118), fw, Theme.S(this, 28));
        _cloudMaxGb.Bounds = new Rectangle(rx + fw + Theme.S(this, 8), Theme.S(this, 118), fw, Theme.S(this, 28));
        _cloudCacheGb.Bounds = new Rectangle(rx + (fw + Theme.S(this, 8)) * 2, Theme.S(this, 118), fw, Theme.S(this, 28));
        _cloudQueueView.Bounds = new Rectangle(rx, Theme.S(this, 206), colW, Theme.S(this, 126));
        int bw = (colW - Theme.S(this, 8)) / 2;
        _cloudUploadAll.Bounds = new Rectangle(rx, Theme.S(this, 338), bw, Theme.S(this, 32));
        _cloudFreeUp.Bounds = new Rectangle(rx + bw + Theme.S(this, 8), Theme.S(this, 338), bw, Theme.S(this, 32));
        _cloudClearCache.Bounds = new Rectangle(rx, Theme.S(this, 378), bw, Theme.S(this, 32));
        _cloudRetry.Bounds = new Rectangle(rx + bw + Theme.S(this, 8), Theme.S(this, 378), bw, Theme.S(this, 32));
        _cloudPauseQueue.Bounds = new Rectangle(rx, Theme.S(this, 418), bw, Theme.S(this, 32));
        _cloudClearFailed.Bounds = new Rectangle(rx + bw + Theme.S(this, 8), Theme.S(this, 418), bw, Theme.S(this, 32));
        _cloudError.Bounds = new Rectangle(rx, Theme.S(this, 462), colW - Theme.S(this, 146), Theme.S(this, 32));
        _cloudSave.Bounds = new Rectangle(rx + colW - Theme.S(this, 138), Theme.S(this, 460), Theme.S(this, 138), Theme.S(this, 34));

        // About
        c = _aboutCard; cw = c.Width;
        _aboutLogo.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 44), Theme.S(this, 68), Theme.S(this, 68));
        _aboutTitle.Bounds = new Rectangle(Theme.S(this, 100), Theme.S(this, 40), Theme.S(this, 320), Theme.S(this, 28));
        _aboutVersion.Bounds = new Rectangle(Theme.S(this, 100), Theme.S(this, 68), Theme.S(this, 220), Theme.S(this, 18));
        _aboutCredit.Bounds = new Rectangle(Theme.S(this, 100), Theme.S(this, 86), Theme.S(this, 220), Theme.S(this, 18));
        _aboutInstagram.Location = new Point(Theme.S(this, 100), Theme.S(this, 106));
        _aboutCopyright.Bounds = new Rectangle(cw - Theme.S(this, 18) - Theme.S(this, 300), Theme.S(this, 44), Theme.S(this, 300), Theme.S(this, 18));
        _aboutCopyright.TextAlign = ContentAlignment.MiddleRight;
        _aboutLicense.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 136), cw - Theme.S(this, 36), Theme.S(this, 92));
        _updateLabel.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 240), Math.Max(Theme.S(this, 120), cw - Theme.S(this, 18) - Theme.S(this, 164) - Theme.S(this, 16)), Theme.S(this, 32));
        _updateButton.Bounds = new Rectangle(cw - Theme.S(this, 18) - Theme.S(this, 150), Theme.S(this, 240), Theme.S(this, 150), Theme.S(this, 32));
    }

    // ------------------------------------------------------------------ Painting (labels/hints)

    /// <summary>Card width in logical (96 DPI) units – DrawText scales logical coordinates to device pixels.</summary>
    private static int LogicalWidth(Control c) => (int)Math.Round(c.Width / (c.DeviceDpi / 96f));

    private void PaintGeneralCard(Graphics g, DrawCard c)
    {
        int lw = LogicalWidth(c);
        int half = (lw - 36 - 24) / 2;
        int lx = 18, rx = lx + half + 24;
        DrawText(g, c, "Global clip hotkey", lx, 42, half, 18, Theme.TextMuted);
        DrawText(g, c, "Start with Windows (autostart)", rx + 46, 46, half - 46, 22, Theme.Text);
        DrawText(g, c, "Starts automatically when you sign in to Windows.", rx + 46, 68, half - 46, 16, Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Automatic updates", rx + 46, 84, half - 46, 22, Theme.Text);
        DrawText(g, c, _host.Settings.AutoUpdateEnabled ? "On – checks GitHub and downloads installers in the background." : "Off – check manually under About & license.", rx + 46, 106, half - 46, 16, _host.Settings.AutoUpdateEnabled ? Theme.Accent : Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Click the field, then press your key or key combination (e.g. F9 or Ctrl+Shift+F9). Saved immediately – Esc cancels. Letters/digits need Ctrl, Alt or Shift.", lx, 108, half - 12, 36, Theme.TextDim, Theme.FontTiny,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        DrawText(g, c, _ffmpegText, 18, 156, lw - 36, 16, _ffmpegColor, Theme.FontTiny);
    }

    private void PaintPreviewCard(Graphics g, DrawCard c)
    {
        int lw = LogicalWidth(c);
        int half = (lw - 36 - 24) / 2;
        int lx = 18, rx = lx + half + 24;
        DrawText(g, c, "Hover preview sound (global)", lx + 46, 46, half - 46, 22, Theme.Text);
        DrawText(g, c, _host.Settings.PreviewSoundEnabled ? "On – hover previews play audio." : "Off – hover previews are muted.", lx + 46, 68, half - 46, 16, _host.Settings.PreviewSoundEnabled ? Theme.Accent : Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Microphone noise gate", lx + 46, 86, half - 46, 22, Theme.Text);
        DrawText(g, c, _host.Settings.MicNoiseGateEnabled ? "On – mutes mic background noise in speech pauses (keyboard, fans)." : "Off – raw microphone signal.", lx + 46, 108, half - 46, 16, _host.Settings.MicNoiseGateEnabled ? Theme.Accent : Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Noise gate threshold", lx, 128, half, 18, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "Opens above the threshold, closes 10 dB below it (live preview).", lx, 178, half, 18, Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Hover preview delay", rx, 46, half, 18, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "Preview volume", rx, 104, half - 56, 18, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "Microphone test", rx, 158, half, 18, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "green = safe · yellow = near limit · red = clipping", rx, 264, half, 16, Theme.TextDim, Theme.FontTiny);
    }

    // ---------------------------------------------------------------- Microphone live/clap test

    private void OnMicTestTick()
    {
        if (_micBusy) return;
        var m = _micMonitor;
        if (m == null || !m.IsRunning) return;
        double peak = m.PeakDb, rms = m.RmsDb;
        _micLevelBar.SetValues(rms, _clapMeasuring ? m.MaxPeakDb : peak);
        if (_clapMeasuring) return;
        int threshold = _host.Settings.MicNoiseGateThresholdDb;
        bool open = peak >= threshold;
        _micTestLabel.ForeColor = open ? Theme.Green : Theme.TextDim;
        _micTestLabel.Text = $"Live: {peak:0} dBFS peak ({rms:0} RMS) · gate would be {(open ? "OPEN" : "closed")}.";
    }

    private async Task<bool> StartMicMonitorAsync(bool live)
    {
        if (_micBusy) return false;
        _micBusy = true;
        UpdateMicButtons();
        try
        {
            _micMonitor ??= new MicLevelMonitor();
            string? deviceId = _host.Settings.MicDeviceId;
            // WASAPI device startup can take a moment (especially after the device was idle) - never block the UI thread.
            if (!_micMonitor.IsRunning) await Task.Run(() => _micMonitor.Start(deviceId));
            if (IsDisposed) return false;
            _micLive = live;
            _micLevelBar.Reset();
            _micTestTimer.Start();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Microphone test could not start", ex);
            try { await Task.Run(() => _micMonitor?.Stop()); } catch { /* ignore */ }
            _micLive = false;
            _micTestTimer.Stop();
            if (!IsDisposed)
            {
                _micTestLabel.ForeColor = Theme.Amber;
                _micTestLabel.Text = "Microphone test failed: " + ex.Message;
            }
            return false;
        }
        finally
        {
            _micBusy = false;
            if (!IsDisposed) UpdateMicButtons();
        }
    }

    private void UpdateMicButtons()
    {
        if (_micLiveButton == null || _micLiveButton.IsDisposed) return;
        _micLiveButton.Text = _micBusy ? "Please wait…" : _micLive ? "Stop test" : "Live test";
        _micLiveButton.Icon = _micLive ? AppIcon.Stop : AppIcon.Mic;
        _micLiveButton.Enabled = !_micBusy;
        if (_micClapButton != null && !_micClapButton.IsDisposed) _micClapButton.Enabled = !_micBusy && !_clapMeasuring;
        _micLiveButton.Invalidate();
    }

    private async Task ToggleMicLiveTestAsync()
    {
        if (_micBusy) return;
        if (_micLive) { await StopMicTestAsync(); return; }
        _micTestLabel.ForeColor = Theme.TextMuted;
        _micTestLabel.Text = "Starting microphone…";
        if (!await StartMicMonitorAsync(live: true) || IsDisposed) return;
        _micTestLabel.ForeColor = Theme.TextDim;
        _micTestLabel.Text = "Listening… speak normally, then be quiet to watch the gate.";
    }

    private async Task StopMicTestAsync()
    {
        _clapTestId++;
        _clapMeasuring = false;
        _micTestTimer.Stop();
        _micBusy = true;
        UpdateMicButtons();
        if (_micTestLabel != null && !_micTestLabel.IsDisposed)
        {
            _micTestLabel.ForeColor = Theme.TextMuted;
            _micTestLabel.Text = "Stopping microphone…";
        }
        try { await Task.Run(() => _micMonitor?.Stop()); } catch { /* ignore */ }
        _micBusy = false;
        _micLive = false;
        if (IsDisposed) return;
        _micLevelBar.Reset();
        _micTestLabel.ForeColor = Theme.TextDim;
        _micTestLabel.Text = "Start Live test or Clap test – nothing is recorded.";
        UpdateMicButtons();
    }

    private async Task RunClapTestAsync()
    {
        if (_clapMeasuring || _micBusy) return;
        bool wasLive = _micLive;
        int id = ++_clapTestId;
        _clapMeasuring = true;
        UpdateMicButtons();
        if (!await StartMicMonitorAsync(live: wasLive))
        {
            _clapMeasuring = false;
            if (!IsDisposed) UpdateMicButtons();
            return;
        }
        if (IsDisposed || id != _clapTestId)
        {
            _clapMeasuring = false;
            if (!IsDisposed) UpdateMicButtons();
            return;
        }
        _micMonitor!.ResetPeak();
        _micLevelBar.Reset();
        _micTestLabel.ForeColor = Theme.TextMuted;
        _micTestLabel.Text = "Clap or speak loudly – measuring peak for 3 seconds…";
        try { await Task.Delay(3000); } catch { /* ignore */ }
        if (IsDisposed || id != _clapTestId) return;
        _clapMeasuring = false;
        double peak = _micMonitor.MaxPeakDb;
        int threshold = _host.Settings.MicNoiseGateThresholdDb;
        bool above = peak >= threshold;
        _micLevelBar.SetValues(peak, peak);
        _micTestLabel.ForeColor = above ? Theme.Green : Theme.Amber;
        _micTestLabel.Text = above
            ? $"Clap detected: {peak:0} dBFS peak – above {threshold} dB, gate opens."
            : $"Peak {peak:0} dBFS – below {threshold} dB, gate stays closed (try a lower threshold).";
        if (!wasLive)
        {
            _micTestTimer.Stop();
            try { await Task.Run(() => _micMonitor.Stop()); } catch { /* ignore */ }
            _micLive = false;
        }
        if (!IsDisposed) UpdateMicButtons();
    }

    private void StopMicTest()
    {
        _clapTestId++;
        _clapMeasuring = false;
        _micBusy = false;
        _micTestTimer.Stop();
        try { _micMonitor?.Stop(); } catch { /* ignore */ }
        _micLive = false;
        if (_micLevelBar != null && !_micLevelBar.IsDisposed) _micLevelBar.Reset();
        if (_micClapButton != null && !_micClapButton.IsDisposed) _micClapButton.Enabled = true;
        if (_micTestLabel != null && !_micTestLabel.IsDisposed)
        {
            _micTestLabel.ForeColor = Theme.TextDim;
            _micTestLabel.Text = "Start Live test or Clap test – nothing is recorded.";
        }
        UpdateMicButtons();
    }

    private void PaintAnalyzerCard(Graphics g, DrawCard c)
    {
        // Summary, scan button, list and status are regular controls; card paints the title only.
    }

    private static int PreviewDelayFromIndex(int index) => index switch { 0 => 150, 1 => 300, 2 => 500, _ => 900 };

    private static int IndexFromPreviewDelay(int ms) => ms <= 200 ? 0 : ms <= 400 ? 1 : ms <= 700 ? 2 : 3;

    private void PaintStorageCard(Graphics g, DrawCard c)
    {
        int lw = LogicalWidth(c);
        DrawText(g, c, _storageStatsText, 18, 38, lw - 36, 18, Theme.TextMuted);
        DrawText(g, c, "Data folder (clips, library.db, settings, logs, cache)", 18, 68, lw - 36, 18, Theme.TextMuted);
        DrawText(g, c, "“Use folder” = switch & rebuild index  ·  “Move all data here” = move clips, index, settings, logs & cache, then rebuild  ·  “Rebuild index from MKVs” = re-read all MKV tags in place.", 18, 171, lw - 36, 15, Theme.TextDim, Theme.FontTiny,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    private void PaintSoundCard(Graphics g, DrawCard c)
    {
        int lw = LogicalWidth(c);
        DrawText(g, c, "Play clip sound on F9 / hotkey", 64, 46, lw - 82, 24, Theme.Text);
        DrawText(g, c, _soundFileText, 18, 76, lw - 36, 18, _soundFileColor);
        DrawText(g, c, "Volume", 18, 104, 54, 22, Theme.TextMuted);
        DrawText(g, c, _host.Settings.ClipSoundVolume + "%", lw - 72, 104, 54, 22, _host.Settings.ClipSoundEnabled ? Theme.Text : Theme.TextDim, Theme.FontLabel, Theme.RightCenter);
        DrawText(g, c, "WAV / MP3 / OGG / FLAC / M4A. PC Audio is muted while the sound plays.", 360, 134, lw - 378, 32, Theme.TextDim, Theme.FontTiny,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    private void PaintOverlayCard(Graphics g, DrawCard c)
    {
        int lw = LogicalWidth(c);
        DrawText(g, c, "Show short “Clipped!” overlay after saving (default: off)", 64, 46, lw - 82, 24, Theme.Text);
        DrawText(g, c, "Click-through, top-most window without any game hook – only brief visual feedback.", 18, 116, lw - 36, 16, Theme.TextDim, Theme.FontTiny);
    }

    private void PaintCloudCard(Graphics g, DrawCard c)
    {
        int lw = LogicalWidth(c);
        int colW = (lw - 36 - 24) / 2;
        int lx = 18, rx = lx + colW + 24;
        DrawText(g, c, "Enable cloud mode", lx + 44, 47, colW - 44, 22, Theme.Text);
        DrawText(g, c, "Public URL (HTTPS behind your reverse proxy, used for share links)", lx, 80, colW, 16, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "LAN URL (optional, preferred for API / streaming / upload)", lx, 132, colW, 16, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "Prefer LAN URL when reachable (public URL as fallback)", lx + 44, 189, colW - 44, 22, Theme.Text);
        DrawText(g, c, "Use LAN URL for uploads when available", lx + 44, 215, colW - 44, 22, Theme.Text);
        DrawText(g, c, "Upload new clips automatically (F9 / Medal imports)", lx + 44, 241, colW - 44, 22, Theme.Text);
        DrawText(g, c, "Upload only on LAN (never upload over the internet)", lx + 44, 267, colW - 44, 22, Theme.Text);
        DrawText(g, c, "Device token (web UI: Devices → Add device)", lx, 298, colW, 16, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "Show", lx + colW - 88, 318, 40, 20, Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Device name (shown in the web UI)", lx, 350, colW, 16, Theme.TextMuted, Theme.FontTiny);

        DrawText(g, c, "Local retention policy", rx, 46, colW, 16, Theme.TextMuted, Theme.FontTiny);
        DrawText(g, c, "Retention days", rx, 100, colW / 3 - 6, 16, Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Max local GB", rx + (colW - 16) / 3 + 8, 100, colW / 3 - 6, 16, Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Playback cache GB", rx + ((colW - 16) / 3 + 8) * 2, 100, colW / 3, 16, Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Applies only to clips verified in the cloud with matching SHA-256. Pending uploads and queued renames are never evicted.", rx, 152, colW, 32, Theme.TextDim, Theme.FontTiny,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        DrawText(g, c, "QUEUE & STORAGE", rx, 190, colW, 14, Theme.TextDim, Theme.FontTiny);
    }

    private void PaintAboutCard(Graphics g, DrawCard c)
    {
        // About texts are regular labels; nothing else to paint here.
    }

    // ------------------------------------------------------------------ State / refresh

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED – double-buffered children, no white boxes while scrolling
            return cp;
        }
    }

    public void RefreshFromSettings()
    {
        int scrollY = Math.Max(0, -_content.AutoScrollPosition.Y);
        _cloudLoading = true;
        var s = _host.Settings;
        _hotkeyBox.SetHotkey(s.HotkeyModifiers, s.HotkeyKey);
        _previewSoundToggle.SetCheckedSilent(s.PreviewSoundEnabled);
        _micGateToggle.SetCheckedSilent(s.MicNoiseGateEnabled);
        _autoUpdateToggle.SetCheckedSilent(s.AutoUpdateEnabled);
        _previewDelayBox.SelectIndexSilent(IndexFromPreviewDelay(s.PreviewHoverDelayMs));
        _previewVolumeSlider.SetValueSilent(s.PreviewSoundVolume);
        _previewVolumePct.Text = s.PreviewSoundVolume + "%";
        _gateSlider.SetValueSilent(s.MicNoiseGateThresholdDb);
        _gateValueLabel.Text = s.MicNoiseGateThresholdDb + " dB";
        _micLevelBar.ThresholdDb = s.MicNoiseGateThresholdDb;
        _autostartToggle.SetCheckedSilent(s.AutostartWithWindows);
        _soundToggle.SetCheckedSilent(s.ClipSoundEnabled);
        _soundVolume.SetValueSilent(s.ClipSoundVolume);
        _overlayToggle.SetCheckedSilent(s.OverlayEnabled);
        _overlayTextBox.Text = s.OverlayText;
        RefreshSoundFileText();
        bool ff = !string.IsNullOrEmpty(_host.FfmpegPath) && File.Exists(_host.FfmpegPath);
        _ffmpegText = ff ? "FFmpeg: " + _host.FfmpegPath : "FFmpeg missing – video and export are unavailable (please install FFmpeg).";
        _ffmpegColor = ff ? Theme.TextMuted : Theme.Amber;

        // Cloud controls
        var c = s.Cloud;
        _cloudEnable.SetCheckedSilent(c.Enabled);
        _cloudPublicUrl.Text = c.PublicUrl;
        _cloudLanUrl.Text = c.LanUrl;
        _cloudPreferLan.SetCheckedSilent(c.UseLanPreferentially);
        _cloudLanUploads.SetCheckedSilent(c.UseLanForUploads);
        _cloudAutoUpload.SetCheckedSilent(c.UploadAuto);
        _cloudOnlyLan.SetCheckedSilent(c.UploadOnlyOnLan);
        _cloudToken.Text = CloudToken.Unprotect(c.DeviceToken);
        _cloudDeviceName.Text = c.DeviceName;
        _cloudDays.Text = c.RetentionDays.ToString();
        _cloudMaxGb.Text = c.RetentionMaxGb.ToString();
        _cloudCacheGb.Text = c.CacheMaxGb.ToString();
        _cloudRetention.SelectIndexSilent(c.RetentionMode switch { "days" => 1, "maxGb" => 2, "cloudOnly" => 3, _ => 0 });
        if (!_pathBox.Focused) _pathBox.Text = AppPaths.DataDir;
        try { _aboutVersion.Text = "Version " + (Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "2.3.0"); } catch { /* ignore */ }
        _cloudLoading = false;
        UpdateStorageInfo();
        RefreshCloudStatus();
        if (!_updateBusy) SetUpdateResult(_host.UpdateResult);
        foreach (var card in new[] { _generalCard, _previewCard, _storageCard, _analyzerCard, _soundCard, _overlayCard, _cloudCard, _aboutCard }) card.Invalidate();
        if (scrollY > 0) _content.AutoScrollPosition = new Point(0, scrollY);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) StopMicTest();
        else if (_section == 2 && !_analyzerScanned && !_analyzerBusy) _ = ScanAnalyzerAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopMicTest();
            _micTestTimer.Dispose();
            try { _micMonitor?.Dispose(); } catch { /* ignore */ }
        }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ Update checker UI

    /// <summary>Refreshes the About update row from the host state (check result, download progress, installer ready).</summary>
    public void RefreshUpdateUi()
    {
        if (_updateBusy) return;
        SetUpdateResult(_host.UpdateResult);
    }

    private async Task OnUpdateButtonClickAsync()
    {
        if (_host.UpdateDownloading) return;
        if (_host.UpdateInstallerPath != null && File.Exists(_host.UpdateInstallerPath))
        {
            _host.InstallDownloadedUpdate();
            return;
        }
        if (_host.UpdateResult is { Ok: true, Update: { } info })
        {
            _host.StartUpdateDownload(info);
            return;
        }
        await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_updateBusy) return;
        _updateBusy = true;
        _updateButton.Enabled = false;
        _updateButton.Text = "Checking…";
        _updateLabel.ForeColor = Theme.TextMuted;
        _updateLabel.Text = "Checking for updates…";
        _aboutCard.Invalidate();
        try
        {
            await _host.RunUpdateCheckAsync(); // updates the UI via RefreshUpdateUi
        }
        finally
        {
            _updateBusy = false;
            if (!IsDisposed)
            {
                _updateButton.Enabled = true;
                SetUpdateResult(_host.UpdateResult);
            }
        }
    }

    /// <summary>Shows the result of the last update check (null = not checked yet) and the download/install state.</summary>
    public void SetUpdateResult(UpdateCheckResult? res)
    {
        if (_updateLabel == null || _updateLabel.IsDisposed || _updateButton == null || _updateButton.IsDisposed) return;
        var current = MainForm.CurrentAppVersion;
        bool downloading = _host.UpdateDownloading;
        bool ready = _host.UpdateInstallerPath != null && File.Exists(_host.UpdateInstallerPath);
        if (res == null)
        {
            _updateLabel.Text = "Updates: not checked yet. Checks GitHub releases for a newer version.";
            _updateLabel.ForeColor = Theme.TextMuted;
            _updateButton.Text = "Check for updates";
            _updateButton.Style = ButtonStyle.Dark;
            _updateButton.AccentOverride = null;
            _updateButton.Enabled = !downloading;
        }
        else if (!res.Ok)
        {
            _updateLabel.Text = "Update check failed: " + (res.Error ?? "unknown error");
            _updateLabel.ForeColor = Theme.Amber;
            _updateButton.Text = "Check for updates";
            _updateButton.Style = ButtonStyle.Dark;
            _updateButton.AccentOverride = null;
            _updateButton.Enabled = !downloading;
        }
        else if (res.Update != null)
        {
            var info = res.Update;
            if (downloading)
            {
                _updateLabel.Text = $"Downloading update v{info.LatestVersion.ToString(3)}… {_host.UpdateDownloadProgress * 100:0}% (in the background).";
                _updateLabel.ForeColor = Theme.Accent;
                _updateButton.Text = "Downloading…";
                _updateButton.Style = ButtonStyle.Dark;
                _updateButton.AccentOverride = null;
                _updateButton.Enabled = false;
            }
            else if (ready)
            {
                _updateLabel.Text = $"Update v{info.LatestVersion.ToString(3)} is ready – install now (ClipStudio restarts).";
                _updateLabel.ForeColor = Theme.Green;
                _updateButton.Text = "Install update";
                _updateButton.Style = ButtonStyle.Primary;
                _updateButton.AccentOverride = Theme.Accent;
                _updateButton.Enabled = true;
            }
            else
            {
                _updateLabel.Text = $"Update available: v{info.LatestVersion.ToString(3)} (installed: v{current.ToString(3)}) – download the installer.";
                _updateLabel.ForeColor = Theme.Accent;
                _updateButton.Text = "Download update";
                _updateButton.Style = ButtonStyle.Primary;
                _updateButton.AccentOverride = Theme.Accent;
                _updateButton.Enabled = true;
            }
        }
        else
        {
            _updateLabel.Text = $"You are up to date (v{current.ToString(3)}).";
            _updateLabel.ForeColor = Theme.Green;
            _updateButton.Text = "Check for updates";
            _updateButton.Style = ButtonStyle.Dark;
            _updateButton.AccentOverride = null;
            _updateButton.Enabled = !downloading;
        }
        _updateButton.Invalidate();
        _aboutCard?.Invalidate();
    }

    private void RefreshSoundFileText()
    {
        string path = _host.Settings.ClipSoundPath;
        if (string.IsNullOrWhiteSpace(path)) { _soundFileText = "Built-in sound: soft pop"; _soundFileColor = Theme.TextMuted; return; }
        if (!File.Exists(path))
        {
            _soundFileText = "Custom file missing – using the built-in sound: " + Path.GetFileName(path);
            _soundFileColor = Theme.Amber;
            return;
        }
        _soundFileText = "Custom file: " + Path.GetFileName(path);
        _soundFileColor = Theme.TextMuted;
    }

    public void UpdateStorageInfo()
    {
        try
        {
            var st = StorageService.GetStats(AppPaths.DataDir);
            string free = st.DriveReady ? " · " + UiFormat.FileSize(st.FreeBytes) + " free" : "";
            _storageStatsText = $"Data folder: {AppPaths.DataDir}  ·  {st.ClipCount} clip(s) · {UiFormat.FileSize(st.TotalBytes)} used (clips {UiFormat.FileSize(st.ClipsBytes)}, cache {UiFormat.FileSize(st.CacheBytes)}, logs {UiFormat.FileSize(st.LogsBytes)}, index {UiFormat.FileSize(st.DbBytes)}){free}";
        }
        catch { _storageStatsText = "Data folder: " + AppPaths.DataDir; }
        _storageCard?.Invalidate();
    }

    public void RefreshCloudStatus()
    {
        if (_cloudQueueView == null || _cloudQueueView.IsDisposed) return;
        try
        {
            var s = _host.Settings.Cloud;
            string headline;
            Color headColor;
            string sub;
            if (!s.Enabled)
            {
                headline = "Cloud mode is off – the library shows local clips only.";
                headColor = Theme.TextMuted;
                sub = string.Empty;
            }
            else if (!s.IsConfigured)
            {
                headline = "Cloud mode is not fully configured (URL + token required).";
                headColor = Theme.Amber;
                sub = string.Empty;
            }
            else if (_host.CloudIndex.Online)
            {
                headline = $"Connected: {_host.CloudIndex.InstanceName ?? "Cloud server"}";
                headColor = Theme.Green;
                sub = $"Cloud library: {_host.CloudIndex.Clips.Count} clip(s) · updated {(_host.CloudIndex.FetchedAtUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "never")}";
            }
            else
            {
                headline = "Cloud offline" + (string.IsNullOrWhiteSpace(_host.CloudIndex.LastError) ? string.Empty : " – " + _host.CloudIndex.LastError);
                headColor = Theme.Amber;
                sub = $"Cached cloud index: {_host.CloudIndex.Clips.Count} clip(s)";
            }

            var snap = _host.CloudQueue.Snapshot();
            var rows = new List<CloudQueueRow>();
            foreach (var u in snap.Uploads.Take(3))
            {
                string state;
                Color color;
                double progress = -1;
                if (u.Failed || u.State == "failed")
                {
                    state = "failed";
                    color = Theme.Red;
                }
                else if (u.State == "uploading")
                {
                    state = $"uploading {Math.Clamp(u.Progress, 0, 100):0}%";
                    color = Theme.Accent;
                    progress = Math.Clamp(u.Progress / 100.0, 0, 1);
                }
                else if (u.State == "waiting")
                {
                    double wait = u.NextAttemptUtc.HasValue ? Math.Max(0, (u.NextAttemptUtc.Value - DateTime.UtcNow).TotalSeconds) : 0;
                    state = $"retry in {wait:0}s" + (u.Attempts > 0 ? $" (try {u.Attempts + 1})" : string.Empty);
                    color = Theme.Amber;
                }
                else
                {
                    state = "queued";
                    color = Theme.TextMuted;
                }
                rows.Add(new CloudQueueRow { Title = u.FileName, State = state, Progress = progress, Color = color });
            }
            var extras = new List<string>();
            if (snap.Uploads.Count == 0 && snap.PatchCount == 0) extras.Add("Upload queue: empty");
            else
            {
                string q = $"Uploads: {snap.Uploads.Count}";
                if (snap.Uploads.Count > 3) q += $" (+{snap.Uploads.Count - 3} more)";
                if (snap.PatchCount > 0) q += $" · renames pending: {snap.PatchCount}";
                extras.Add(q);
                if (snap.Paused) extras.Add("Queue paused – click “Retry queue now”.");
                var firstErr = snap.Uploads.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u.LastError));
                if (firstErr != null) extras.Add("Last error: " + firstErr.LastError);
            }
            var (cacheBytes, cacheFiles) = CloudPlaybackCache.GetStats(AppPaths.DataDir);
            int localCount = 0;
            try { localCount = _host.Library.GetAll().Count; } catch { /* ignore */ }
            string footer = $"This PC: {localCount} clip(s) · playback cache {UiFormat.FileSize(cacheBytes)} ({cacheFiles} file(s))";
            string baseUrl = _host.CloudIndex.Online && !string.IsNullOrWhiteSpace(_host.CloudIndex.BaseUrl) ? "Base URL: " + _host.CloudIndex.BaseUrl + " · " : string.Empty;
            _cloudQueueView.SetContent(headline, headColor, (baseUrl + sub).Trim().Length > 0 ? baseUrl + sub : null, rows, string.Join(" · ", extras), footer);
            _cloudConnStatus.Text = _cloudConnText;
            _cloudConnStatus.ForeColor = _cloudConnColor;
            if (_cloudPauseQueue != null && !_cloudPauseQueue.IsDisposed)
            {
                string want = snap.Paused ? "Resume queue" : "Pause queue";
                if (_cloudPauseQueue.Text != want) { _cloudPauseQueue.Text = want; _cloudPauseQueue.Invalidate(); }
            }
        }
        catch (Exception ex)
        {
            _cloudQueueView.SetContent("Status unavailable", Theme.Amber, ex.Message, [], null, string.Empty);
        }
        _cloudCard?.Invalidate();
    }

    // ------------------------------------------------------------------ Storage analyzer

    private async Task ScanAnalyzerAsync()
    {
        if (_analyzerBusy) return;
        _analyzerBusy = true;
        _analyzerScanButton.Enabled = false;
        _analyzerSummary.Text = "Scanning the local library for the largest clips and duplicate files …";
        _analyzerStatus.Text = "Reading file sizes …";
        _analyzerCard.Invalidate();
        try
        {
            var clips = _host.Library.GetAll();
            var progress = new Progress<string>(p => { if (!IsDisposed) _analyzerStatus.Text = p; });
            var res = await Task.Run(() => StorageAnalyzer.AnalyzeAsync(clips, AppPaths.DataDir, progress));
            if (IsDisposed) return;
            _analyzerScanned = true;
            string free = res.DriveReady ? UiFormat.FileSize(res.FreeBytes) + " free" : "free space unknown";
            _analyzerSummary.Text = $"Local library: {res.ClipCount} clip(s) · {UiFormat.FileSize(res.TotalBytes)} · {free}.\nDuplicates: {res.DuplicateGroups.Count} group(s) · {UiFormat.FileSize(res.DuplicateWastedBytes)} wasted.";
            _analyzerList.SetItems(res.Largest);
            _analyzerStatus.Text = res.DuplicateGroups.Count > 0
                ? $"Duplicate groups: {string.Join(", ", res.DuplicateGroups.Take(3).Select(g => $"{g.Clips.Count}× {UiFormat.FileSize(g.SizeBytes)}"))}{(res.DuplicateGroups.Count > 3 ? " …" : "")} · {res.HashedFiles} file(s) hashed. The list shows the 10 largest local clips."
                : $"No duplicate files found ({res.HashedFiles} file(s) hashed). The list shows the 10 largest local clips.";
        }
        catch (Exception ex)
        {
            Log.Warn("Storage analyzer failed", ex);
            if (!IsDisposed)
            {
                _analyzerSummary.Text = "Analyzer failed: " + ex.Message;
                _analyzerStatus.Text = "The scan could not be completed.";
            }
        }
        finally
        {
            _analyzerBusy = false;
            if (!IsDisposed)
            {
                _analyzerScanButton.Enabled = true;
                _analyzerCard.Invalidate();
            }
        }
    }

    private void RevealClip(LibraryClip clip)
    {
        if (!clip.IsLocal || string.IsNullOrEmpty(clip.FilePath) || !File.Exists(clip.FilePath))
        {
            _host.SetToast("Clip file not found on this PC.", ToastKind.Warning, 3);
            return;
        }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{clip.FilePath}\"") { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Log.Warn("Explorer could not be opened", ex);
            _host.SetToast("Folder could not be opened: " + ex.Message, ToastKind.Warning, 4);
        }
    }

    private void DeleteAnalyzerClip(LibraryClip clip)
    {
        if (!clip.IsLocal) return;
        var r = MessageBox.Show(this,
            $"Move this clip from this PC to the Recycle Bin?\n\n{ClipTitles.DisplayTitle(clip)}\n{UiFormat.FileSize(clip.SizeBytes)} · {UiFormat.DurationShort(clip.DurationSeconds)}",
            "Storage analyzer", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes) return;
        _host.RemoveFromThisPc(clip);
        _analyzerScanned = false;
        _ = ScanAnalyzerAsync();
    }

    // ------------------------------------------------------------------ Actions: hotkey, sound, overlay

    private void OnHotkeyCaptured(uint modifiers, uint key)
    {
        bool plainLetterOrDigit = modifiers == 0 && ((key >= 0x30 && key <= 0x39) || (key >= 0x41 && key <= 0x5A));
        if (plainLetterOrDigit)
        {
            _host.SetToast("Use Ctrl, Alt or Shift with letters/digits – or a function key like F9.", ToastKind.Warning, 4);
            _hotkeyBox.SetHotkey(_host.Settings.HotkeyModifiers, _host.Settings.HotkeyKey);
            return;
        }
        if (_host.TryUpdateHotkey(modifiers, key)) _hotkeyBox.SetHotkey(modifiers, key);
        else _hotkeyBox.SetHotkey(_host.Settings.HotkeyModifiers, _host.Settings.HotkeyKey);
    }

    private async Task TestEncodersAsync()
    {
        if (string.IsNullOrWhiteSpace(_host.FfmpegPath) || !File.Exists(_host.FfmpegPath))
        {
            _encoderStatus.Text = "FFmpeg missing – encoders cannot be tested.";
            _encoderStatus.ForeColor = Theme.Amber;
            _generalCard.Invalidate();
            return;
        }
        _encoderTest.Enabled = false;
        _encoderStatus.ForeColor = Theme.Amber;
        _encoderStatus.Text = "Testing encoders (AMF/NVENC/QSV/software) …";
        _generalCard.Invalidate();
        try
        {
            var avail = await Task.Run(() => EncoderDetector.GetAvailable(_host.FfmpegPath, forceRefresh: true));
            string hw = string.Join(", ", avail.Where(a => a.Hardware).Select(a => a.Name));
            string sw = string.Join(", ", avail.Where(a => !a.Hardware).Select(a => a.Name));
            _encoderStatus.ForeColor = Theme.TextDim;
            _encoderStatus.Text = "Hardware: " + (string.IsNullOrEmpty(hw) ? "none" : hw) + " | Software: " + sw;
            _host.CapturePageControl?.RefreshEncoderInfo();
            _host.SetToast("Encoder test finished.", ToastKind.Info, 3);
        }
        catch (Exception ex)
        {
            _encoderStatus.ForeColor = Theme.Amber;
            _encoderStatus.Text = "Encoder test failed: " + ex.Message;
        }
        finally
        {
            _encoderTest.Enabled = true;
            _generalCard.Invalidate();
        }
    }

    private void PreviewClipSound()
    {
        _host.Settings.ClipSoundEnabled = _soundToggle.Checked;
        _host.Settings.ClipSoundVolume = _soundVolume.Value;
        if (_host.Settings.ClipSoundVolume <= 0)
        {
            _host.SetToast("Volume is 0% – please increase it.", ToastKind.Warning, 3);
            return;
        }
        _host.ClipSound.Play(_host.Settings, preview: true);
    }

    private void ChooseSoundFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose clip sound",
            Filter = "Audio (*.wav;*.mp3;*.ogg;*.flac;*.m4a)|*.wav;*.mp3;*.ogg;*.flac;*.m4a|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _host.Settings.ClipSoundPath = dlg.FileName;
        _host.MarkSettingsDirty();
        RefreshSoundFileText();
        _soundCard.Invalidate();
        _host.SetToast("Clip sound: " + Path.GetFileName(dlg.FileName), ToastKind.Info, 3);
    }

    // ------------------------------------------------------------------ Actions: storage & index

    private static string SafeFullPath(string path)
    {
        try { return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFullPath(path.Trim().Trim('"')); }
        catch { return string.Empty; }
    }

    private void SetStorageBusy(bool busy, string? status, Color? color = null)
    {
        _storageBusy = busy;
        bool en = !busy;
        _browseButton.Enabled = en; _useButton.Enabled = en; _moveButton.Enabled = en; _rebuildButton.Enabled = en; _clearCacheButton.Enabled = en; _openFolderButton.Enabled = en; _pathBox.Enabled = en;
        if (status != null)
        {
            _storageStatus.Text = status;
            _storageStatus.ForeColor = color ?? (busy ? Theme.Amber : Theme.TextMuted);
        }
    }

    private void BrowseDataFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose data folder (clips, library.db, config, cache, logs)", UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_pathBox.Text) ? _pathBox.Text : AppPaths.DataDir
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _pathBox.Text = dlg.SelectedPath;
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo { FileName = AppPaths.DataDir, UseShellExecute = true });
        }
        catch (Exception ex) { _host.SetToast("Data folder could not be opened: " + ex.Message, ToastKind.Warning, 4); }
    }

    private void ClearCache()
    {
        if (_storageBusy) return;
        if (StorageBlocked()) { SetStorageBusy(false, "Clearing the cache is not possible while recording or importing.", Theme.Amber); return; }
        try
        {
            long freed = StorageService.ClearCache(AppPaths.DataDir);
            SetStorageBusy(false, $"Cache cleared: {UiFormat.FileSize(freed)} freed. Thumbnails are regenerated when needed.", Theme.TextMuted);
            UpdateStorageInfo();
            _host.SetToast("Cache cleared.", ToastKind.Info, 3);
        }
        catch (Exception ex)
        {
            SetStorageBusy(false, "Clearing the cache failed: " + ex.Message, Theme.Red);
        }
    }

    private bool StorageBlocked()
    {
        if (_host.CapturePageControl != null && (_host.CapturePageControl.IsCapturing || _host.CapturePageControl.IsBusy))
        {
            _host.SetToast("Please stop the recording before changing the library storage.", ToastKind.Warning, 4);
            return true;
        }
        if (_host.ImportPageControl != null && _host.ImportPageControl.IsImporting)
        {
            _host.SetToast("Please stop the import before changing the library storage.", ToastKind.Warning, 4);
            return true;
        }
        return false;
    }

    private async Task RebuildIndexAsync()
    {
        if (_storageBusy) return;
        if (StorageBlocked()) { SetStorageBusy(false, "Rebuild cancelled – recording or import in progress.", Theme.Amber); return; }
        var r = MessageBox.Show(this, "Rebuild the library index completely from the MKV files?\nThe MKVs themselves remain unchanged.", "Rebuild index", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        SetStorageBusy(true, "Rebuilding index from the MKV files …");
        try
        {
            var progress = new Progress<SyncProgress>(p => _storageStatus.Text = $"Rebuilding index: {p.Done}/{p.Total} – {p.Current}");
            var res = await Task.Run(() => _host.Library.RebuildAsync(progress));
            SetStorageBusy(false, $"Index rebuilt: {res.TotalFiles} MKV file(s) read, {res.Errors} error(s).", res.Errors > 0 ? Theme.Amber : Theme.TextMuted);
            _host.LibraryPageControl?.ReloadFromLibrary(force: true);
            UpdateStorageInfo();
            _host.SetToast("Library index rebuilt.", ToastKind.Info, 4);
            _ = _host.RefreshCloudAsync(false);
        }
        catch (Exception ex)
        {
            Log.Error("Rebuilding the index failed", ex);
            SetStorageBusy(false, "Rebuilding the index failed: " + ex.Message, Theme.Red);
        }
    }

    private async Task UseFolderAsync()
    {
        if (_storageBusy) return;
        if (StorageBlocked()) { SetStorageBusy(false, "Switch cancelled – recording or import in progress.", Theme.Amber); return; }
        string target = SafeFullPath(_pathBox.Text);
        if (target.Length == 0) { SetStorageBusy(false, "Invalid folder path.", Theme.Red); return; }
        string current = SafeFullPath(AppPaths.DataDir);
        bool same = string.Equals(target, current, StringComparison.OrdinalIgnoreCase);
        try
        {
            if (!same)
            {
                if (File.Exists(target)) { SetStorageBusy(false, "The path is a file, not a folder.", Theme.Red); return; }
                string? root = Path.GetPathRoot(target);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) { SetStorageBusy(false, "The drive does not exist.", Theme.Red); return; }
                Directory.CreateDirectory(target);
            }
        }
        catch (Exception ex) { SetStorageBusy(false, "Invalid folder: " + ex.Message, Theme.Red); return; }

        SetStorageBusy(true, same ? "Rebuilding index …" : "Switching data folder and rebuilding index …");
        try
        {
            var (files, errors) = await Task.Run(async () =>
            {
                var lib = new LibraryService(target, _host.FfmpegPath, _host.FfprobePath);
                var res = await lib.RebuildAsync();
                return (res.TotalFiles, res.Errors);
            });
            if (files == 0 && !same)
            {
                var confirm = MessageBox.Show(this, $"No MKV files were found in:\n{Path.Combine(target, "clips")}\n\nUse this folder as the (empty) library anyway?", "Use folder", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (confirm != DialogResult.Yes) { SetStorageBusy(false, "Cancelled.", Theme.TextMuted); return; }
            }
            _host.ApplyDataDirChange(target);
            _pathBox.Text = AppPaths.DataDir;
            UpdateStorageInfo();
            SetStorageBusy(false, files == 0
                ? $"Data folder set to {target}. No MKV files found – the library is empty."
                : $"Data folder set to {target}: {files} MKV file(s) indexed, {errors} error(s).", errors > 0 ? Theme.Amber : Theme.TextMuted);
        }
        catch (Exception ex)
        {
            Log.Error("Switching data folder failed", ex);
            SetStorageBusy(false, "Rebuilding the index failed: " + ex.Message, Theme.Red);
        }
    }

    private async Task MoveAllDataAsync()
    {
        if (_storageBusy) return;
        if (StorageBlocked()) { SetStorageBusy(false, "Move cancelled – recording or import in progress.", Theme.Amber); return; }
        string target = SafeFullPath(_pathBox.Text);
        if (target.Length == 0) { SetStorageBusy(false, "Invalid folder path.", Theme.Red); return; }
        string current = SafeFullPath(AppPaths.DataDir);
        if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase)) { SetStorageBusy(false, "The target folder is already the current data folder.", Theme.TextMuted); return; }
        try
        {
            string? root = Path.GetPathRoot(target);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) { SetStorageBusy(false, "The target drive does not exist.", Theme.Red); return; }
            if (target.StartsWith(current + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                current.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                SetStorageBusy(false, "The target folder must not be inside the current data folder (or the other way round).", Theme.Red);
                return;
            }
        }
        catch (Exception ex) { SetStorageBusy(false, "Invalid folder: " + ex.Message, Theme.Red); return; }

        var confirm = MessageBox.Show(this,
            $"Move all data to:\n{target}\n\nMoved: clips (MKVs), library.db, settings, logs and cache.\nThe old folder is deleted if it is empty afterwards. The index is rebuilt at the new location.",
            "Move data folder", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes) return;

        SetStorageBusy(true, "Moving data …");
        var progress = new Progress<string>(s => _storageStatus.Text = s);
        try
        {
            var res = await StorageService.MoveDataFolderAsync(current, target, progress);
            if (!res.Success)
            {
                UpdateStorageInfo();
                SetStorageBusy(false, "Move failed: " + (res.Error ?? "unknown error") + (res.Errors.Count > 0 ? " (" + res.Errors[0] + ")" : ""), Theme.Red);
                if (res.FilesMoved > 0) MessageBox.Show(this, "Some files were already moved to:\n" + target + "\n\nPlease check both folders before continuing.", "Move data folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetStorageBusy(true, "Rebuilding index at the new location …");
            int files = 0, errors = 0;
            try
            {
                var lib = new LibraryService(target, _host.FfmpegPath, _host.FfprobePath);
                var rr = await lib.RebuildAsync();
                files = rr.TotalFiles; errors = rr.Errors;
            }
            catch (Exception ex) { Log.Error("Rebuilding the index after moving failed", ex); }
            _host.ApplyDataDirChange(target);
            _pathBox.Text = AppPaths.DataDir;
            UpdateStorageInfo();
            SetStorageBusy(false, $"Moved {res.FilesMoved} file(s) ({UiFormat.FileSize(res.MovedBytes)}) to {target} – index rebuilt: {files} clip(s).", errors > 0 ? Theme.Amber : Theme.TextMuted);
        }
        catch (Exception ex)
        {
            Log.Error("Moving the data folder failed", ex);
            SetStorageBusy(false, "Move failed: " + ex.Message, Theme.Red);
        }
    }

    // ------------------------------------------------------------------ Actions: cloud

    private CloudSettings BuildCloudCandidate(out string? error)
    {
        error = null;
        string pub = _cloudPublicUrl.Text.Trim();
        string lan = _cloudLanUrl.Text.Trim();
        string token = _cloudToken.Text.Trim();
        if (pub.Length > 0 && !IsHttpUrl(pub)) { error = "Public URL must start with http:// or https://."; return _host.Settings.Cloud; }
        if (lan.Length > 0 && !IsHttpUrl(lan)) { error = "LAN URL must start with http:// or https://."; return _host.Settings.Cloud; }
        if (_cloudEnable.Checked && pub.Length == 0 && lan.Length == 0) { error = "Enter a public and/or LAN URL."; return _host.Settings.Cloud; }
        if (_cloudEnable.Checked && token.Length == 0) { error = "Enter the device token (create one in the web UI under Devices)."; return _host.Settings.Cloud; }
        if (!int.TryParse(_cloudDays.Text.Trim(), out int days) || days < 1 || days > 3650) { error = "Retention days must be between 1 and 3650."; return _host.Settings.Cloud; }
        if (!int.TryParse(_cloudMaxGb.Text.Trim(), out int maxGb) || maxGb < 1 || maxGb > 100000) { error = "Max local GB must be between 1 and 100000."; return _host.Settings.Cloud; }
        if (!int.TryParse(_cloudCacheGb.Text.Trim(), out int cacheGb) || cacheGb < 1 || cacheGb > 100000) { error = "Playback cache GB must be between 1 and 100000."; return _host.Settings.Cloud; }
        return new CloudSettings
        {
            Enabled = _cloudEnable.Checked,
            PublicUrl = pub,
            LanUrl = lan,
            UseLanPreferentially = _cloudPreferLan.Checked,
            UseLanForUploads = _cloudLanUploads.Checked,
            DeviceToken = CloudToken.Protect(token),
            DeviceName = string.IsNullOrWhiteSpace(_cloudDeviceName.Text) ? Environment.MachineName : _cloudDeviceName.Text.Trim(),
            UploadAuto = _cloudAutoUpload.Checked,
            UploadOnlyOnLan = _cloudOnlyLan.Checked,
            RetentionMode = _cloudRetention.SelectedIndex switch { 1 => "days", 2 => "maxGb", 3 => "cloudOnly", _ => "keepAll" },
            RetentionDays = days,
            RetentionMaxGb = maxGb,
            CacheMaxGb = cacheGb
        };
    }

    private static bool IsHttpUrl(string s) => Uri.TryCreate(s, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private void SaveCloudSettings()
    {
        var candidate = BuildCloudCandidate(out var error);
        if (error != null) { SetCloudError(error, Theme.Red); return; }
        candidate.Normalize();
        _host.Settings.Cloud = candidate;
        _host.Settings.Save();
        _host.ApplyCloudSettingsChanged();
        SetCloudError(candidate.Enabled ? "Saved – cloud settings applied." : "Saved – cloud mode is off.", Theme.Green);
        _host.SetToast("Cloud settings saved.", ToastKind.Info, 3);
        RefreshCloudStatus();
    }

    private void SetCloudError(string text, Color color)
    {
        _cloudError.Text = text;
        _cloudError.ForeColor = color;
    }

    private async Task TestCloudConnectionAsync()
    {
        if (_cloudBusy) return;
        var candidate = BuildCloudCandidate(out var error);
        if (error != null) { SetCloudError(error, Theme.Red); return; }
        candidate.Normalize();
        candidate.Enabled = true;
        _cloudBusy = true;
        _cloudTest.Enabled = false;
        _cloudConnText = "Testing connection …";
        _cloudConnColor = Theme.Amber;
        RefreshCloudStatus();
        try
        {
            var tmp = AppSettings.CreateDefault();
            tmp.Cloud = candidate;
            using var client = new CloudClient(tmp);
            var res = await client.TestConnectionAsync();
            _cloudConnColor = res.Ok ? Theme.Green : Theme.Amber;
            _cloudConnText = res.Message + (res.Ok && res.InstanceName != null ? $" ({res.InstanceName} {res.Version})" : string.Empty);
        }
        catch (Exception ex)
        {
            _cloudConnColor = Theme.Red;
            _cloudConnText = "Connection test failed: " + ex.Message;
        }
        finally
        {
            _cloudBusy = false;
            _cloudTest.Enabled = true;
            RefreshCloudStatus();
        }
    }

    private void UploadAllLocalClips()
    {
        if (!_host.Settings.Cloud.IsConfigured) { SetCloudError("Save cloud settings first (URL + token).", Theme.Amber); return; }
        int n = _host.UploadAllLocalClips();
        SetCloudError(n > 0 ? $"Queued {n} local clip(s) for upload." : "All local clips are already verified in the cloud.", n > 0 ? Theme.Green : Theme.TextMuted);
        RefreshCloudStatus();
    }

    private async Task FreeUpLocalSpaceAsync()
    {
        if (_cloudBusy) return;
        if (!_host.Settings.Cloud.IsConfigured) { SetCloudError("Save cloud settings first (URL + token).", Theme.Amber); return; }
        var r = MessageBox.Show(this,
            "Free up local space?\n\nAll local clips that are verified in the cloud (matching SHA-256) and have no pending upload or rename are removed from this PC.\nThe cloud copies stay available; cloud-only clips can be saved back to this PC at any time.",
            "Free up local space", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes) return;
        _cloudBusy = true;
        _cloudFreeUp.Enabled = false;
        SetCloudError("Checking verified clips and freeing space …", Theme.TextMuted);
        try
        {
            var res = await _host.FreeUpLocalSpaceAsync();
            SetCloudError(res.EvictedCount > 0
                ? $"{res.EvictedCount} clip(s) removed from this PC ({UiFormat.FileSize(res.BytesFreed)} freed). They remain in the cloud."
                : "No clip could be freed (none verified / idle, or cloud offline).", res.EvictedCount > 0 ? Theme.Green : Theme.TextMuted);
        }
        catch (Exception ex) { SetCloudError("Free up failed: " + ex.Message, Theme.Red); }
        finally
        {
            _cloudBusy = false;
            _cloudFreeUp.Enabled = true;
            UpdateStorageInfo();
            RefreshCloudStatus();
        }
    }

    private void ClearPlaybackCache()
    {
        long freed = CloudPlaybackCache.Clear(AppPaths.DataDir);
        SetCloudError($"Playback cache cleared ({UiFormat.FileSize(freed)} freed).", Theme.Green);
        RefreshCloudStatus();
    }

    private void RetryCloudQueue()
    {
        _host.CloudQueue.Pause(false);
        _host.CloudQueue.RetryNow();
        if (_host.Settings.Cloud.IsConfigured) _host.CloudQueue.Start();
        SetCloudError("Retrying queued uploads and renames now.", Theme.Green);
        RefreshCloudStatus();
    }

    private void ToggleCloudQueuePause()
    {
        bool paused = _host.CloudQueue.IsPaused;
        _host.CloudQueue.Pause(!paused);
        SetCloudError(!paused ? "Upload queue paused." : "Upload queue resumed.", !paused ? Theme.Amber : Theme.Green);
        RefreshCloudStatus();
    }

    private void ClearFailedCloudUploads()
    {
        _host.CloudQueue.ClearFailed();
        SetCloudError("Failed uploads removed from the queue.", Theme.TextMuted);
        RefreshCloudStatus();
    }
}
