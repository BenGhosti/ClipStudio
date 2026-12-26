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
    private bool _layingOut;

    // Cards
    private readonly DrawCard _generalCard, _storageCard, _soundCard, _overlayCard, _cloudCard, _aboutCard;

    // General / hotkey / preview sound / encoders
    private readonly HotkeyCaptureBox _hotkeyBox;
    private readonly FlatButton _hotkeyReset, _encoderTest;
    private readonly ToggleSwitch _previewSoundToggle, _autostartToggle;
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
    private readonly FlatButton _cloudTest, _cloudSave, _cloudUploadAll, _cloudFreeUp, _cloudClearCache, _cloudRetry;
    private readonly Label _cloudConnStatus, _cloudQueueStatus, _cloudError;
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
    private string? _updateDownloadUrl;

    public SettingsPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        AutoScroll = true;
        _content = new Panel { BackColor = Theme.Bg, Location = new Point(0, 0) };
        Controls.Add(_content);

        _generalCard = MakeCard("GENERAL · HOTKEY · HOVER PREVIEW", PaintGeneralCard);
        _storageCard = MakeCard("LIBRARY & STORAGE", PaintStorageCard);
        _soundCard = MakeCard("CLIP SOUND", PaintSoundCard);
        _overlayCard = MakeCard("OVERLAY", PaintOverlayCard);
        _cloudCard = MakeCard("CLIPSTUDIO CLOUD (PC + CLOUD LIBRARY)", PaintCloudCard);
        _aboutCard = MakeCard("ABOUT & LICENSE", PaintAboutCard);
        _content.Controls.AddRange([_generalCard, _storageCard, _soundCard, _overlayCard, _cloudCard, _aboutCard]);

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
        _previewSoundToggle = new ToggleSwitch { BackColor = Theme.Card };
        _previewSoundToggle.CheckedChanged += (_, _) =>
        {
            if (_cloudLoading) return;
            _host.Settings.PreviewSoundEnabled = _previewSoundToggle.Checked;
            _host.MarkSettingsDirty();
            _generalCard.Invalidate();
        };
        _generalCard.Controls.Add(_previewSoundToggle);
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
        _encoderTest = MakeButton("Test encoders again", AppIcon.Refresh, ButtonStyle.Dark);
        _encoderTest.Click += async (_, _) => await TestEncodersAsync();
        _generalCard.Controls.Add(_encoderTest);
        _encoderStatus = MakeCardLabel(Theme.FontTiny, Theme.TextDim);
        _encoderStatus.AutoEllipsis = false;
        _encoderStatus.Text = "Tests AMF/NVENC/QSV and software encoders.";
        _generalCard.Controls.Add(_encoderStatus);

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
        _cloudConnStatus = MakeCardLabel(Theme.FontSmall, Theme.TextMuted);
        _cloudQueueStatus = MakeCardLabel(Theme.FontSmall, Theme.TextMuted);
        _cloudError = MakeCardLabel(Theme.FontSmall, Theme.Red);
        _cloudCard.Controls.AddRange([
            _cloudEnable, _cloudPreferLan, _cloudLanUploads, _cloudAutoUpload, _cloudOnlyLan, _cloudShowToken,
            _cloudPublicUrl, _cloudLanUrl, _cloudToken, _cloudDeviceName, _cloudDays, _cloudMaxGb, _cloudCacheGb, _cloudRetention,
            _cloudTest, _cloudSave, _cloudUploadAll, _cloudFreeUp, _cloudClearCache, _cloudRetry,
            _cloudConnStatus, _cloudQueueStatus, _cloudError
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
        int max = Math.Max(0, _content.Height - ClientSize.Height);
        int current = Math.Max(0, -AutoScrollPosition.Y);
        int target = Math.Clamp(current - e.Delta, 0, max);
        if (target != current) AutoScrollPosition = new Point(0, target);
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
            // ClientSize already excludes the vertical scrollbar once AutoScroll shows it.
            int cw = Math.Max(Theme.S(this, 640), ClientSize.Width);
            _content.Width = cw;
            int pad = Theme.S(this, 16), gap = Theme.S(this, 14), y = Theme.S(this, 12);
            void Place(DrawCard card, int height)
            {
                card.Bounds = new Rectangle(pad, y, Math.Max(Theme.S(this, 400), cw - pad * 2), Theme.S(this, height));
                y += card.Height + gap;
            }
            Place(_generalCard, 232);
            Place(_storageCard, 232);
            Place(_soundCard, 180);
            Place(_overlayCard, 146);
            Place(_cloudCard, 500);
            Place(_aboutCard, 286);
            _content.Height = y + Theme.S(this, 8);
            LayoutCards();
        }
        finally { _layingOut = false; }
    }

    private void LayoutCards()
    {
        if (_hotkeyBox is null || _aboutLicense is null || _cloudSave is null || _storageStatus is null) return;
        // General
        var c = _generalCard;
        int cw = c.Width;
        int half = (cw - Theme.S(this, 36) - Theme.S(this, 24)) / 2;
        int lx = Theme.S(this, 18), rx = lx + half + Theme.S(this, 24);
        _hotkeyBox.Bounds = new Rectangle(lx, Theme.S(this, 64), Math.Min(Theme.S(this, 260), half - Theme.S(this, 118)), Theme.S(this, 36));
        _hotkeyReset.Bounds = new Rectangle(_hotkeyBox.Right + Theme.S(this, 8), Theme.S(this, 64), Theme.S(this, 110), Theme.S(this, 36));
        _previewSoundToggle.Bounds = new Rectangle(rx, Theme.S(this, 48), Theme.S(this, 36), Theme.S(this, 20));
        _autostartToggle.Bounds = new Rectangle(rx, Theme.S(this, 112), Theme.S(this, 36), Theme.S(this, 20));
        _encoderTest.Bounds = new Rectangle(Theme.S(this, 18), Theme.S(this, 180), Theme.S(this, 168), Theme.S(this, 32));
        _encoderStatus.Bounds = new Rectangle(Theme.S(this, 196), Theme.S(this, 176), cw - Theme.S(this, 36) - Theme.S(this, 178), Theme.S(this, 40));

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
        _cloudQueueStatus.Bounds = new Rectangle(rx, Theme.S(this, 206), colW, Theme.S(this, 126));
        int bw = (colW - Theme.S(this, 8)) / 2;
        _cloudUploadAll.Bounds = new Rectangle(rx, Theme.S(this, 338), bw, Theme.S(this, 32));
        _cloudFreeUp.Bounds = new Rectangle(rx + bw + Theme.S(this, 8), Theme.S(this, 338), bw, Theme.S(this, 32));
        _cloudClearCache.Bounds = new Rectangle(rx, Theme.S(this, 378), bw, Theme.S(this, 32));
        _cloudRetry.Bounds = new Rectangle(rx + bw + Theme.S(this, 8), Theme.S(this, 378), bw, Theme.S(this, 32));
        _cloudError.Bounds = new Rectangle(rx, Theme.S(this, 424), colW - Theme.S(this, 146), Theme.S(this, 32));
        _cloudSave.Bounds = new Rectangle(rx + colW - Theme.S(this, 138), Theme.S(this, 422), Theme.S(this, 138), Theme.S(this, 34));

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
        DrawText(g, c, "Hover preview sound (global)", rx + 46, 46, half - 46, 22, Theme.Text);
        DrawText(g, c, _host.Settings.PreviewSoundEnabled ? "On – hover previews play audio." : "Off – hover previews are muted.", rx + 46, 68, half - 46, 16, _host.Settings.PreviewSoundEnabled ? Theme.Accent : Theme.TextDim, Theme.FontTiny);
        DrawText(g, c, "Start ClipStudio with Windows (autostart)", rx + 46, 110, half - 46, 22, Theme.Text);
        DrawText(g, c, "Click the field, then press your key or key combination (e.g. F9 or Ctrl+Shift+F9). Saved immediately – Esc cancels. Letters/digits need Ctrl, Alt or Shift.", lx, 108, half - 12, 36, Theme.TextDim, Theme.FontTiny,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        DrawText(g, c, _ffmpegText, 18, 156, lw - 36, 16, _ffmpegColor, Theme.FontTiny);
    }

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
        DrawText(g, c, "Applies only to clips verified in the cloud with matching SHA-256. Pinned clips, pending uploads and queued renames are never evicted.", rx, 152, colW, 32, Theme.TextDim, Theme.FontTiny,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        DrawText(g, c, "QUEUE & STORAGE", rx, 190, colW, 14, Theme.TextDim, Theme.FontTiny);
    }

    private void PaintAboutCard(Graphics g, DrawCard c)
    {
        // About texts are regular labels; nothing else to paint here.
    }

    // ------------------------------------------------------------------ State / refresh

    public void RefreshFromSettings()
    {
        _cloudLoading = true;
        var s = _host.Settings;
        _hotkeyBox.SetHotkey(s.HotkeyModifiers, s.HotkeyKey);
        _previewSoundToggle.SetCheckedSilent(s.PreviewSoundEnabled);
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
        foreach (var card in new[] { _generalCard, _storageCard, _soundCard, _overlayCard, _cloudCard, _aboutCard }) card.Invalidate();
        PerformLayout();
    }

    // ------------------------------------------------------------------ Update checker UI

    private async Task OnUpdateButtonClickAsync()
    {
        if (_updateDownloadUrl != null)
        {
            try { Process.Start(new ProcessStartInfo(_updateDownloadUrl) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                Log.Warn("Update download link could not be opened", ex);
                _host.SetToast("Download page could not be opened: " + ex.Message, ToastKind.Warning, 4);
            }
            return;
        }
        await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_updateBusy) return;
        _updateBusy = true;
        _updateDownloadUrl = null;
        _updateButton.Enabled = false;
        _updateButton.Text = "Checking…";
        _updateLabel.ForeColor = Theme.TextMuted;
        _updateLabel.Text = "Checking for updates…";
        _aboutCard.Invalidate();
        try
        {
            await _host.RunUpdateCheckAsync(); // updates the UI via SetUpdateResult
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

    /// <summary>Shows the result of the last update check (null = not checked yet).</summary>
    public void SetUpdateResult(UpdateCheckResult? res)
    {
        if (_updateLabel == null || _updateLabel.IsDisposed || _updateButton == null || _updateButton.IsDisposed) return;
        var current = MainForm.CurrentAppVersion;
        if (res == null)
        {
            _updateLabel.Text = "Updates: not checked yet. Checks GitHub releases for a newer version.";
            _updateLabel.ForeColor = Theme.TextMuted;
            _updateDownloadUrl = null;
            _updateButton.Text = "Check for updates";
            _updateButton.Style = ButtonStyle.Dark;
            _updateButton.AccentOverride = null;
        }
        else if (!res.Ok)
        {
            _updateLabel.Text = "Update check failed: " + (res.Error ?? "unknown error");
            _updateLabel.ForeColor = Theme.Amber;
            _updateDownloadUrl = null;
            _updateButton.Text = "Check for updates";
            _updateButton.Style = ButtonStyle.Dark;
            _updateButton.AccentOverride = null;
        }
        else if (res.Update != null)
        {
            var info = res.Update;
            _updateLabel.Text = $"Update available: v{info.LatestVersion.ToString(3)} (installed: v{current.ToString(3)}) – download the new installer from GitHub.";
            _updateLabel.ForeColor = Theme.Accent;
            _updateDownloadUrl = info.InstallerUrl ?? info.ReleaseUrl;
            _updateButton.Text = "Download update";
            _updateButton.Style = ButtonStyle.Primary;
            _updateButton.AccentOverride = Theme.Accent;
        }
        else
        {
            _updateLabel.Text = $"You are up to date (v{current.ToString(3)}).";
            _updateLabel.ForeColor = Theme.Green;
            _updateDownloadUrl = null;
            _updateButton.Text = "Check for updates";
            _updateButton.Style = ButtonStyle.Dark;
            _updateButton.AccentOverride = null;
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
        if (_cloudQueueStatus == null || _cloudQueueStatus.IsDisposed) return;
        try
        {
            var s = _host.Settings.Cloud;
            var lines = new List<string>();
            if (!s.Enabled) lines.Add("Cloud mode is off – the library shows local clips only.");
            else if (!s.IsConfigured) lines.Add("Cloud mode is not fully configured (URL + token required).");
            else if (_host.CloudIndex.Online)
            {
                lines.Add($"Connected: {_host.CloudIndex.InstanceName ?? "Cloud server"}");
                lines.Add($"Base URL: {_host.CloudIndex.BaseUrl ?? _host.CloudApi.CurrentBaseUrl}");
                lines.Add($"Cloud library: {_host.CloudIndex.Clips.Count} clip(s) · updated {(_host.CloudIndex.FetchedAtUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "never")}");
            }
            else
            {
                lines.Add("Cloud offline" + (string.IsNullOrWhiteSpace(_host.CloudIndex.LastError) ? string.Empty : " – " + _host.CloudIndex.LastError));
                lines.Add($"Cached cloud index: {_host.CloudIndex.Clips.Count} clip(s)");
            }
            var snap = _host.CloudQueue.Snapshot();
            if (snap.Uploads.Count == 0 && snap.PatchCount == 0) lines.Add("Upload queue: empty");
            else
            {
                string q = $"Upload queue: {snap.Uploads.Count} upload(s)";
                if (snap.PatchCount > 0) q += $" · {snap.PatchCount} rename(s) pending";
                lines.Add(q);
                foreach (var u in snap.Uploads.Take(2))
                {
                    if (u.State == "uploading") lines.Add($"  ↑ {u.FileName} – {u.Progress:0}%");
                    else if (u.State == "waiting") lines.Add($"  ! {u.FileName} – retry in {(u.NextAttemptUtc.HasValue ? Math.Max(0, (u.NextAttemptUtc.Value - DateTime.UtcNow).TotalSeconds) : 0):0}s");
                    else lines.Add($"  • {u.FileName} – queued");
                }
                if (snap.Uploads.Count > 2) lines.Add($"  … and {snap.Uploads.Count - 2} more");
            }
            var (cacheBytes, cacheFiles) = CloudPlaybackCache.GetStats(AppPaths.DataDir);
            int localCount = 0;
            try { localCount = _host.Library.GetAll().Count; } catch { /* ignore */ }
            lines.Add($"Local library: {localCount} clip(s) · playback cache: {UiFormat.FileSize(cacheBytes)} ({cacheFiles} file(s))");
            _cloudQueueStatus.Text = string.Join("\n", lines);
            _cloudConnStatus.Text = _cloudConnText;
            _cloudConnStatus.ForeColor = _cloudConnColor;
        }
        catch (Exception ex)
        {
            _cloudQueueStatus.Text = "Status unavailable: " + ex.Message;
        }
        _cloudCard?.Invalidate();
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
            "Free up local space?\n\nAll local clips that are verified in the cloud (matching SHA-256), not pinned and have no pending upload or rename are removed from this PC.\nThe cloud copies stay available; cloud-only clips can be saved back to this PC at any time.",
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
                : "No clip could be freed (none verified + unpinned, or cloud offline).", res.EvictedCount > 0 ? Theme.Green : Theme.TextMuted);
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
        _host.CloudQueue.RetryNow();
        if (_host.Settings.Cloud.IsConfigured) _host.CloudQueue.Start();
        SetCloudError("Retrying queued uploads and renames now.", Theme.Green);
        RefreshCloudStatus();
    }
}
