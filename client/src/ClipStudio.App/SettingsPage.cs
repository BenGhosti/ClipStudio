using System.Diagnostics;
using System.Drawing.Drawing2D;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Einstellungen: Speicher, Hotkey, Clip-Sound, Overlay, Allgemein/Encoder, Einrichtung – responsiv layoutet.</summary>
internal sealed class SettingsPage : Panel
{
    private sealed class DrawCard : RoundedPanel
    {
        public Action<Graphics, DrawCard>? Painter;
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Painter?.Invoke(e.Graphics, this); }
    }

    private readonly MainForm _host;
    private readonly DrawCard _storageCard, _hotkeyCard, _soundCard, _overlayCard, _generalCard, _setupCard, _cloudCard;

    private readonly DropdownBox _hotkeyKeyBox;
    private readonly ToggleSwitch _modCtrl, _modAlt, _modShift, _soundToggle, _overlayToggle, _autostartToggle;
    private readonly FlatButton _hotkeyApply, _soundPreview, _soundChoose, _soundDefault, _overlayPreview, _storageSetup, _storageOpen, _storageManager, _encoderTest, _rebuildIndex, _setupButton, _aboutButton, _cloudOpen;
    private readonly GainSlider _soundVolume;
    private readonly TextBox _overlayTextBox;

    private bool _loading;
    private string _statsText = string.Empty;
    private string _generalStatus = "Encoder test checks AMF/NVENC/QSV and software encoders.";
    private string _rebuildStatus = string.Empty;

    public SettingsPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _storageCard = MakeCard("STORAGE & LIBRARY");
        _hotkeyCard = MakeCard("HOTKEY (GLOBAL)");
        _soundCard = MakeCard("CLIP SOUND");
        _overlayCard = MakeCard("OVERLAY");
        _generalCard = MakeCard("GENERAL & ENCODER");
        _setupCard = MakeCard("SETUP");
        _cloudCard = MakeCard("CLIPSTUDIO CLOUD");
        Controls.AddRange([_storageCard, _hotkeyCard, _soundCard, _overlayCard, _generalCard, _setupCard, _cloudCard]);

        // Storage
        _storageSetup = new FlatButton { Text = "Change data folder / Setup…", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _storageSetup.Click += (_, _) => _host.OpenSetupAssistant(0);
        _storageCard.Controls.Add(_storageSetup);
        _storageOpen = new FlatButton { Text = "Open folder", Icon = AppIcon.External, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _storageOpen.Click += (_, _) => OpenDataFolder();
        _storageCard.Controls.Add(_storageOpen);
        _storageManager = new FlatButton { Text = "Storage manager…", Icon = AppIcon.Save, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _storageManager.Click += (_, _) => _host.OpenStorageManager();
        _storageCard.Controls.Add(_storageManager);
        _storageCard.Painter = PaintStorageCard;

        // Hotkey
        _hotkeyKeyBox = new DropdownBox { BackColor = Theme.Card };
        _hotkeyKeyBox.SetItems(HotkeyHelper.Keys.Select(k => k.Label));
        _hotkeyCard.Controls.Add(_hotkeyKeyBox);
        _modCtrl = new ToggleSwitch { BackColor = Theme.Card };
        _modAlt = new ToggleSwitch { BackColor = Theme.Card };
        _modShift = new ToggleSwitch { BackColor = Theme.Card };
        _hotkeyCard.Controls.AddRange([_modCtrl, _modAlt, _modShift]);
        _hotkeyApply = new FlatButton { Text = "Apply", Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _hotkeyApply.Click += (_, _) => ApplyHotkey();
        _hotkeyCard.Controls.Add(_hotkeyApply);
        _hotkeyCard.Painter = PaintHotkeyCard;

        // Clip sound
        _soundToggle = new ToggleSwitch { BackColor = Theme.Card };
        _soundToggle.CheckedChanged += (_, _) => { if (_loading) return; _host.Settings.ClipSoundEnabled = _soundToggle.Checked; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        _soundCard.Controls.Add(_soundToggle);
        _soundVolume = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Accent, Minimum = 0, Maximum = 100 };
        _soundVolume.ValueChanged += (_, _) => { if (_loading) return; _host.Settings.ClipSoundVolume = _soundVolume.Value; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        _soundCard.Controls.Add(_soundVolume);
        _soundPreview = new FlatButton { Text = "Play", Icon = AppIcon.Play, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _soundPreview.Click += (_, _) => PreviewSound();
        _soundChoose = new FlatButton { Text = "Choose file…", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _soundChoose.Click += (_, _) => ChooseSoundFile();
        _soundDefault = new FlatButton { Text = "Default", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _soundDefault.Click += (_, _) => { _host.Settings.ClipSoundPath = string.Empty; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        _soundCard.Controls.AddRange([_soundPreview, _soundChoose, _soundDefault]);
        _soundCard.Painter = PaintSoundCard;

        // Overlay
        _overlayToggle = new ToggleSwitch { BackColor = Theme.Card };
        _overlayToggle.CheckedChanged += (_, _) => { if (_loading) return; _host.Settings.OverlayEnabled = _overlayToggle.Checked; _host.MarkSettingsDirty(); _overlayCard.Invalidate(); };
        _overlayCard.Controls.Add(_overlayToggle);
        _overlayTextBox = new TextBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase, MaxLength = 40 };
        _overlayTextBox.TextChanged += (_, _) => { if (_loading) return; _host.Settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox.Text) ? "Clipped!" : _overlayTextBox.Text.Trim(); _host.MarkSettingsDirty(); };
        _overlayCard.Controls.Add(_overlayTextBox);
        _overlayPreview = new FlatButton { Text = "Preview", Icon = AppIcon.Play, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _overlayPreview.Click += (_, _) => { _host.Settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox.Text) ? "Clipped!" : _overlayTextBox.Text.Trim(); _host.ShowOverlay(); };
        _overlayCard.Controls.Add(_overlayPreview);
        _overlayCard.Painter = PaintOverlayCard;

        // General
        _autostartToggle = new ToggleSwitch { BackColor = Theme.Card };
        _autostartToggle.CheckedChanged += (_, _) => { if (_loading) return; _host.Settings.AutostartWithWindows = _autostartToggle.Checked; MainForm.ApplyAutostart(_autostartToggle.Checked); _host.MarkSettingsDirty(); _generalCard.Invalidate(); };
        _generalCard.Controls.Add(_autostartToggle);
        _encoderTest = new FlatButton { Text = "Test encoders again", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _encoderTest.Click += async (_, _) => await TestEncodersAsync();
        _rebuildIndex = new FlatButton { Text = "Rebuild index from MKVs", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _rebuildIndex.Click += async (_, _) => await RebuildIndexAsync();
        _generalCard.Controls.AddRange([_encoderTest, _rebuildIndex]);
        _generalCard.Painter = PaintGeneralCard;

        // Setup
        _setupButton = new FlatButton { Text = "Reopen setup assistant", Icon = AppIcon.Refresh, IconSize = 14, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _setupButton.Click += (_, _) => _host.OpenSetupAssistant(0);
        _setupCard.Controls.Add(_setupButton);
        _aboutButton = new FlatButton { Text = "About & license…", Icon = AppIcon.External, IconSize = 12, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _aboutButton.Click += (_, _) => { using var dlg = new AboutDialog(); dlg.ShowDialog(this); };
        _setupCard.Controls.Add(_aboutButton);
        _setupCard.Painter = PaintSetupCard;

        // ClipStudio Cloud
        _cloudOpen = new FlatButton { Text = "Cloud settings…", Icon = AppIcon.External, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _cloudOpen.Click += (_, _) => _host.OpenCloudSettings();
        _cloudCard.Controls.Add(_cloudOpen);
        _cloudCard.Painter = PaintCloudCard;

        RefreshFromSettings();
    }

    private static DrawCard MakeCard(string title) => new()
    {
        FillColor = Theme.Card, BorderColor = Theme.Border, Radius = 15, BackColor = Theme.Bg,
        Painter = (g, c) => TextRenderer.DrawText(g, title, Theme.FontSection, new Rectangle(Theme.S(c, 14), Theme.S(c, 10), c.Width - Theme.S(c, 28), Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter)
    };

    // ---------- Responsives Layout ----------

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_storageCard is null || _hotkeyCard is null || _soundCard is null || _overlayCard is null || _generalCard is null || _setupCard is null || _cloudCard is null) return;
        int pad = Theme.S(this, 16), top = Theme.S(this, 8), gap = Theme.S(this, 10), colGap = Theme.S(this, 14);
        int colW = Math.Max(Theme.S(this, 380), (Width - pad * 2 - colGap) / 2);
        int lx = pad, rx = pad + colW + colGap;
        int y = top;
        _storageCard.Bounds = new Rectangle(lx, y, colW, Theme.S(this, 146)); y += _storageCard.Height + gap;
        _hotkeyCard.Bounds = new Rectangle(lx, y, colW, Theme.S(this, 132)); y += _hotkeyCard.Height + gap;
        _soundCard.Bounds = new Rectangle(lx, y, colW, Theme.S(this, 160));
        y = top;
        _overlayCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 132)); y += _overlayCard.Height + gap;
        _generalCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 148)); y += _generalCard.Height + gap;
        _setupCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 112)); y += _setupCard.Height + gap;
        _cloudCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 124));
        LayoutCardContents();
    }

    private void LayoutCardContents()
    {
        // Während des Konstruktors löst Controls.Add bereits OnLayout aus, bevor alle Controls existieren.
        if (_storageSetup is null || _storageOpen is null || _storageManager is null || _hotkeyKeyBox is null || _modCtrl is null || _modAlt is null || _modShift is null ||
            _hotkeyApply is null || _soundToggle is null || _soundVolume is null || _soundPreview is null || _soundChoose is null || _soundDefault is null ||
            _overlayToggle is null || _overlayTextBox is null || _overlayPreview is null || _autostartToggle is null || _encoderTest is null || _rebuildIndex is null || _setupButton is null || _aboutButton is null || _cloudOpen is null)
            return;
        // Storage
        int cw = _storageCard.Width;
        int bh = Theme.S(this, 34), by = _storageCard.Height - Theme.S(this, 12) - bh;
        int w1 = Theme.S(this, 200), w2 = Theme.S(this, 118), w3 = Theme.S(this, 150);
        int avail = cw - Theme.S(this, 28);
        if (w1 + w2 + w3 + Theme.S(this, 16) > avail) { w2 = Theme.S(this, 104); w3 = Math.Max(Theme.S(this, 118), avail - w1 - w2 - Theme.S(this, 16)); }
        _storageSetup.Bounds = new Rectangle(Theme.S(this, 14), by, w1, bh);
        _storageOpen.Bounds = new Rectangle(Theme.S(this, 14) + w1 + Theme.S(this, 8), by, w2, bh);
        _storageManager.Bounds = new Rectangle(Theme.S(this, 14) + w1 + w2 + Theme.S(this, 16), by, w3, bh);

        // Hotkey
        cw = _hotkeyCard.Width;
        _hotkeyKeyBox.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 60), Theme.S(this, 92), Theme.S(this, 27));
        _modCtrl.Bounds = new Rectangle(Theme.S(this, 118), Theme.S(this, 64), Theme.S(this, 36), Theme.S(this, 20));
        _modAlt.Bounds = new Rectangle(Theme.S(this, 214), Theme.S(this, 64), Theme.S(this, 36), Theme.S(this, 20));
        _modShift.Bounds = new Rectangle(Theme.S(this, 296), Theme.S(this, 64), Theme.S(this, 36), Theme.S(this, 20));
        _hotkeyApply.Bounds = new Rectangle(cw - Theme.S(this, 14) - Theme.S(this, 100), Theme.S(this, 57), Theme.S(this, 100), Theme.S(this, 32));

        // Sound
        cw = _soundCard.Width;
        _soundToggle.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 38), Theme.S(this, 36), Theme.S(this, 20));
        int volLabel = Theme.S(this, 58), pctW = Theme.S(this, 54);
        _soundVolume.Bounds = new Rectangle(Theme.S(this, 14) + volLabel + Theme.S(this, 4), Theme.S(this, 88), Math.Max(Theme.S(this, 80), cw - Theme.S(this, 14) - (Theme.S(this, 14) + volLabel + 4) - Theme.S(this, 14) - pctW - Theme.S(this, 4)), Theme.S(this, 22));
        int sby = Theme.S(this, 116), sbh = Theme.S(this, 32);
        _soundPreview.Bounds = new Rectangle(Theme.S(this, 14), sby, Theme.S(this, 86), sbh);
        _soundChoose.Bounds = new Rectangle(Theme.S(this, 106), sby, Theme.S(this, 122), sbh);
        _soundDefault.Bounds = new Rectangle(Theme.S(this, 234), sby, Theme.S(this, 80), sbh);
        HoverHint = 326;

        // Overlay
        cw = _overlayCard.Width;
        _overlayToggle.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 38), Theme.S(this, 36), Theme.S(this, 20));
        _overlayPreview.Bounds = new Rectangle(cw - Theme.S(this, 14) - Theme.S(this, 96), Theme.S(this, 65), Theme.S(this, 96), Theme.S(this, 32));
        _overlayTextBox.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 68), Math.Max(Theme.S(this, 100), _overlayPreview.Left - Theme.S(this, 22) - Theme.S(this, 8)), Theme.S(this, 27));

        // General
        cw = _generalCard.Width;
        _autostartToggle.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 38), Theme.S(this, 36), Theme.S(this, 20));
        int gbW = (cw - Theme.S(this, 28) - Theme.S(this, 8)) / 2;
        _encoderTest.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 104), gbW, Theme.S(this, 34));
        _rebuildIndex.Bounds = new Rectangle(Theme.S(this, 14) + gbW + Theme.S(this, 8), Theme.S(this, 104), gbW, Theme.S(this, 34));

        // Setup
        _setupButton.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 58), Theme.S(this, 196), Theme.S(this, 34));
        _aboutButton.Bounds = new Rectangle(Theme.S(this, 216), Theme.S(this, 58), Theme.S(this, 138), Theme.S(this, 34));

        // Cloud
        _cloudOpen.Bounds = new Rectangle(Theme.S(this, 14), _cloudCard.Height - Theme.S(this, 36), Theme.S(this, 150), Theme.S(this, 28));
    }

    private int HoverHint { get; set; } = 326;

    // ---------- Karten-Zeichnung ----------

    private void PaintStorageCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        TextRenderer.DrawText(g, "Data folder:  " + AppPaths.DataDir, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 32), w, Theme.S(c, 18)), Theme.Text, Theme.LeftCenter);
        TextRenderer.DrawText(g, _statsText, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 52), w, Theme.S(c, 18)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Installation and data are separate; library = flat clips\\ folder with MKVs (+ library.db as cache).", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 74), w, Theme.S(c, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintHotkeyCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        TextRenderer.DrawText(g, "Current: " + _host.HotkeyDisplay, Theme.FontLabel, new Rectangle(pad, Theme.S(c, 30), c.Width - pad * 2, Theme.S(c, 20)), Theme.Accent, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Ctrl", Theme.FontSmall, new Rectangle(Theme.S(c, 157), Theme.S(c, 60), Theme.S(c, 28), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Alt", Theme.FontSmall, new Rectangle(Theme.S(c, 253), Theme.S(c, 60), Theme.S(c, 28), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Shift", Theme.FontSmall, new Rectangle(Theme.S(c, 335), Theme.S(c, 60), Theme.S(c, 40), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Works globally – even when ClipStudio is not in the foreground. F9 is the default.", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 100), c.Width - pad * 2, Theme.S(c, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintSoundCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        var s = _host.Settings;
        TextRenderer.DrawText(g, "Play when clipping (F9)", Theme.FontSmall, new Rectangle(Theme.S(c, 56), Theme.S(c, 34), Theme.S(c, 300), Theme.S(c, 26)), Theme.Text, Theme.LeftCenter);
        string file = string.IsNullOrWhiteSpace(s.ClipSoundPath) ? "Built-in sound: soft pop" : "Custom file: " + Path.GetFileName(s.ClipSoundPath);
        Color fc = Theme.TextMuted;
        if (!string.IsNullOrWhiteSpace(s.ClipSoundPath) && !File.Exists(s.ClipSoundPath))
        {
            file = "Custom file missing – using the built-in sound: " + Path.GetFileName(s.ClipSoundPath);
            fc = Theme.Amber;
        }
        TextRenderer.DrawText(g, file, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 62), c.Width - pad * 2, Theme.S(c, 18)), fc, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Volume", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 88), Theme.S(c, 56), Theme.S(c, 22)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, s.ClipSoundVolume + "%", Theme.FontLabel, new Rectangle(c.Width - pad - Theme.S(c, 54), Theme.S(c, 88), Theme.S(c, 54), Theme.S(c, 22)), s.ClipSoundEnabled ? Theme.Text : Theme.TextDim, Theme.RightCenter);
        int hx = Theme.S(c, HoverHint);
        TextRenderer.DrawText(g, "WAV/MP3/OGG; PC Audio is muted while the sound plays.", Theme.FontTiny, new Rectangle(hx, Theme.S(c, 112), c.Width - hx - pad, Theme.S(c, 36)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    private void PaintOverlayCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        TextRenderer.DrawText(g, "Short “Clipped!” overlay after F9 (default: off)", Theme.FontSmall, new Rectangle(Theme.S(c, 56), Theme.S(c, 34), c.Width - Theme.S(c, 56) - pad, Theme.S(c, 26)), Theme.Text, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Click-through, TopMost, no game hook – just a small visual feedback.", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 102), c.Width - pad * 2, Theme.S(c, 18)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintGeneralCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        TextRenderer.DrawText(g, "Start with Windows (autostart)", Theme.FontSmall, new Rectangle(Theme.S(c, 56), Theme.S(c, 34), Theme.S(c, 320), Theme.S(c, 26)), Theme.Text, Theme.LeftCenter);
        bool ff = !string.IsNullOrEmpty(_host.FfmpegPath) && File.Exists(_host.FfmpegPath);
        string ffText = ff ? "FFmpeg: " + _host.FfmpegPath : "FFmpeg missing – video/export unavailable (please install FFmpeg).";
        TextRenderer.DrawText(g, ffText, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 62), w, Theme.S(c, 18)), ff ? Theme.TextMuted : Theme.Amber, Theme.LeftCenter);
        string status = _generalStatus;
        Color sc = Theme.TextDim;
        if (status.StartsWith("Encoder test failed") || status.StartsWith("Encoder test failed")) sc = Theme.Amber;
        TextRenderer.DrawText(g, status, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 80), w, Theme.S(c, 20)), sc, Theme.LeftCenter);
    }

    private void PaintCloudCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        var s = _host.Settings.Cloud;
        string line1, line2, line3;
        Color line2Color = Theme.TextMuted;
        if (!s.Enabled)
        {
            line1 = "Cloud mode: off";
            line2 = "Turn it on to upload clips and browse the merged PC + cloud library.";
            line3 = "The library stays local until cloud mode is enabled.";
        }
        else if (!s.IsConfigured)
        {
            line1 = "Cloud mode: on – not configured";
            line2 = "Set the server URL and device token in Cloud settings.";
            line3 = "Uploads wait until both are filled in.";
            line2Color = Theme.Amber;
        }
        else
        {
            var snap = _host.CloudQueue.Snapshot();
            if (_host.CloudIndex.Online)
            {
                line1 = $"Online: {_host.CloudIndex.InstanceName ?? "connected"} · {_host.CloudIndex.Clips.Count} clip(s) in cloud";
                line2 = $"Retention: {s.RetentionModeLabel}";
                line2Color = Theme.TextMuted;
            }
            else
            {
                line1 = "Cloud offline – showing local + cached clips";
                line2 = string.IsNullOrWhiteSpace(_host.CloudIndex.LastError) ? "The server is not reachable." : _host.CloudIndex.LastError!;
                line2Color = Theme.Amber;
            }
            string queue = snap.Uploads.Count > 0 || snap.PatchCount > 0
                ? $"{snap.Uploads.Count} upload(s) queued · {snap.PatchCount} rename(s) queued"
                : (s.UploadAuto ? "Upload auto: on" : "Upload auto: off");
            line3 = $"Device: {s.DeviceName} · {queue}";
        }
        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, line1, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 32), w - Theme.S(c, 150), Theme.S(c, 18)), Theme.Text, flags);
        TextRenderer.DrawText(g, line2, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 51), w, Theme.S(c, 16)), line2Color, flags);
        TextRenderer.DrawText(g, line3, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 68), w - Theme.S(c, 150), Theme.S(c, 16)), Theme.TextDim, flags);
    }

    public void RefreshCloudStatus() => _cloudCard?.Invalidate();

    private void PaintSetupCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        TextRenderer.DrawText(g, "Review data folder, sources, quality, hotkey, sound & overlay once more.", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 30), w, Theme.S(c, 20)), Theme.TextMuted, Theme.LeftCenter);
        int nx = Theme.S(c, 364);
        TextRenderer.DrawText(g, "ClipStudio 2.2.0 · by Ben_Ghosti\ninstagram.com/ben_ghosti", Theme.FontTiny, new Rectangle(nx, Theme.S(c, 52), Math.Max(Theme.S(c, 60), c.Width - nx - pad), Theme.S(c, 42)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    // ---------- Daten / Aktionen ----------

    public void RefreshFromSettings()
    {
        _loading = true;
        var s = _host.Settings;
        int ki = 0;
        for (int i = 0; i < HotkeyHelper.Keys.Length; i++) if (HotkeyHelper.Keys[i].Vk == s.HotkeyKey) { ki = i; break; }
        _hotkeyKeyBox.SelectIndexSilent(ki);
        _modCtrl.SetCheckedSilent((s.HotkeyModifiers & HotkeyHelper.ModControl) != 0);
        _modAlt.SetCheckedSilent((s.HotkeyModifiers & HotkeyHelper.ModAlt) != 0);
        _modShift.SetCheckedSilent((s.HotkeyModifiers & HotkeyHelper.ModShift) != 0);
        _soundToggle.SetCheckedSilent(s.ClipSoundEnabled);
        _soundVolume.SetValueSilent(s.ClipSoundVolume);
        _overlayToggle.SetCheckedSilent(s.OverlayEnabled);
        _overlayTextBox.Text = s.OverlayText;
        _autostartToggle.SetCheckedSilent(s.AutostartWithWindows);
        _loading = false;
        UpdateStorageInfo();
        foreach (var c in new[] { _hotkeyCard, _soundCard, _overlayCard, _generalCard, _storageCard, _setupCard, _cloudCard }) c.Invalidate();
    }

    public void UpdateStorageInfo()
    {
        try
        {
            var st = StorageService.GetStats(AppPaths.DataDir);
            string free = st.DriveReady ? " · " + UiFormat.FileSize(st.FreeBytes) + " free" : "";
            _statsText = $"{st.ClipCount} clip(s) · {UiFormat.FileSize(st.TotalBytes)} used (clips {UiFormat.FileSize(st.ClipsBytes)}, cache {UiFormat.FileSize(st.CacheBytes)}, logs {UiFormat.FileSize(st.LogsBytes)}, index {UiFormat.FileSize(st.DbBytes)}){free}";
        }
        catch { _statsText = "Library: " + AppPaths.ClipsDir; }
        _storageCard?.Invalidate();
    }

    private void ApplyHotkey()
    {
        string label = _hotkeyKeyBox.SelectedItem ?? "F9";
        uint key = HotkeyHelper.KeyForLabel(label);
        uint mods = 0;
        if (_modCtrl.Checked) mods |= HotkeyHelper.ModControl;
        if (_modAlt.Checked) mods |= HotkeyHelper.ModAlt;
        if (_modShift.Checked) mods |= HotkeyHelper.ModShift;
        _host.TryUpdateHotkey(mods, key);
        RefreshFromSettings();
    }

    private void PreviewSound()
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
        _soundCard.Invalidate();
        _host.SetToast("Clip sound: " + Path.GetFileName(dlg.FileName), ToastKind.Info, 3);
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

    private async Task TestEncodersAsync()
    {
        if (string.IsNullOrWhiteSpace(_host.FfmpegPath) || !File.Exists(_host.FfmpegPath))
        {
            _generalStatus = "FFmpeg missing.";
            _generalCard.Invalidate();
            return;
        }
        _encoderTest.Enabled = false;
        _generalStatus = "Testing encoders (AMF/NVENC/QSV/software) …";
        _generalCard.Invalidate();
        try
        {
            var avail = await Task.Run(() => EncoderDetector.GetAvailable(_host.FfmpegPath, forceRefresh: true));
            string hw = string.Join(", ", avail.Where(a => a.Hardware).Select(a => a.Name));
            string sw = string.Join(", ", avail.Where(a => !a.Hardware).Select(a => a.Name));
            _generalStatus = "Hardware: " + (string.IsNullOrEmpty(hw) ? "none" : hw) + " | Software: " + sw;
            _host.CapturePageControl?.RefreshEncoderInfo();
            _host.SetToast("Encoder test finished.", ToastKind.Info, 3);
        }
        catch (Exception ex)
        {
            _generalStatus = "Encoder test failed: " + ex.Message;
        }
        finally
        {
            _encoderTest.Enabled = true;
            _generalCard.Invalidate();
        }
    }

    private async Task RebuildIndexAsync()
    {
        if (_host.CapturePageControl != null && _host.CapturePageControl.IsCapturing)
        {
            _host.SetToast("Please do not rebuild the index while recording.", ToastKind.Warning, 4);
            return;
        }
        var r = MessageBox.Show(this, "Rebuild the library index completely from the MKV files?\nThe MKVs themselves remain unchanged.", "Rebuild index", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        _rebuildIndex.Enabled = false;
        _generalStatus = "Rebuilding index …";
        _generalCard.Invalidate();
        try
        {
            var res = await Task.Run(() => _host.Library.RebuildAsync());
            _generalStatus = $"Index rebuilt: {res.TotalFiles} MKV file(s) read, {res.Errors} error(s).";
            _host.LibraryPageControl?.ReloadFromLibrary();
            UpdateStorageInfo();
            _host.SetToast("Library index rebuilt.", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            _generalStatus = "Rebuild failed: " + ex.Message;
        }
        finally
        {
            _rebuildIndex.Enabled = true;
            _generalCard.Invalidate();
        }
    }
}
