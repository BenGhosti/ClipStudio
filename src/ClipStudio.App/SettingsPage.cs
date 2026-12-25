using System.Diagnostics;
using System.Drawing.Drawing2D;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

internal sealed class SettingsPage : Panel
{
    private sealed class DrawCard : RoundedPanel
    {
        public Action<Graphics, DrawCard>? Painter;
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Painter?.Invoke(e.Graphics, this);
        }
    }

    private readonly MainForm _host;
    private readonly DrawCard _storageCard, _hotkeyCard, _soundCard, _overlayCard, _generalCard, _setupCard;

    private readonly DropdownBox _hotkeyKeyBox;
    private readonly ToggleSwitch _modCtrl, _modAlt, _modShift, _soundToggle, _overlayToggle, _autostartToggle;
    private readonly FlatButton _hotkeyApply, _soundPreview, _soundChoose, _soundDefault, _overlayPreview, _storageSetup, _storageOpen, _encoderTest, _rebuildIndex, _setupButton;
    private readonly GainSlider _soundVolume;
    private readonly TextBox _overlayTextBox;

    private bool _loading;
    private string _statsText = string.Empty;
    private string _generalStatus = "Encoder-Test prüft AMF/NVENC/QSV und Software-Encoder.";
    private string _rebuildStatus = string.Empty;

    public SettingsPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _storageCard = MakeCard("SPEICHERORTE & BIBLIOTHEK");
        _hotkeyCard = MakeCard("HOTKEY (GLOBAL)");
        _soundCard = MakeCard("CLIP-SOUND");
        _overlayCard = MakeCard("OVERLAY");
        _generalCard = MakeCard("ALLGEMEIN & ENCODER");
        _setupCard = MakeCard("EINRICHTUNG");
        Controls.AddRange([_storageCard, _hotkeyCard, _soundCard, _overlayCard, _generalCard, _setupCard]);

        // Speicherorte
        _storageSetup = new FlatButton { Text = "Datenordner ändern / Setup…", Icon = AppIcon.Folder, IconSize = 14, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _storageSetup.Click += (_, _) => _host.OpenSetupAssistant(0);
        Place(_storageCard, _storageSetup, 14, 98, 248, 34);
        _storageOpen = new FlatButton { Text = "Ordner öffnen", Icon = AppIcon.External, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _storageOpen.Click += (_, _) => OpenDataFolder();
        Place(_storageCard, _storageOpen, 270, 98, 140, 34);
        _storageCard.Painter = PaintStorageCard;

        // Hotkey
        _hotkeyKeyBox = new DropdownBox();
        _hotkeyKeyBox.SetItems(HotkeyHelper.Keys.Select(k => k.Label));
        Place(_hotkeyCard, _hotkeyKeyBox, 14, 64, 126, 27);
        _modCtrl = new ToggleSwitch();
        _modAlt = new ToggleSwitch();
        _modShift = new ToggleSwitch();
        Place(_hotkeyCard, _modCtrl, 160, 68, 36, 20);
        Place(_hotkeyCard, _modAlt, 270, 68, 36, 20);
        Place(_hotkeyCard, _modShift, 364, 68, 36, 20);
        _hotkeyApply = new FlatButton { Text = "Übernehmen", Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, Font = Theme.FontButtonSmall };
        _hotkeyApply.Click += (_, _) => ApplyHotkey();
        Place(_hotkeyCard, _hotkeyApply, 508, 62, 124, 32);
        _hotkeyCard.Painter = PaintHotkeyCard;

        // Clip-Sound
        _soundToggle = new ToggleSwitch();
        _soundToggle.CheckedChanged += (_, _) => { if (_loading) return; _host.Settings.ClipSoundEnabled = _soundToggle.Checked; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        Place(_soundCard, _soundToggle, 14, 38, 36, 20);
        _soundVolume = new GainSlider { AccentColor = Theme.Accent, Minimum = 0, Maximum = 100 };
        _soundVolume.ValueChanged += (_, _) => { if (_loading) return; _host.Settings.ClipSoundVolume = _soundVolume.Value; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        Place(_soundCard, _soundVolume, 14, 88, 280, 22);
        _soundPreview = new FlatButton { Text = "Anhören", Icon = AppIcon.Play, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _soundPreview.Click += (_, _) => PreviewSound();
        Place(_soundCard, _soundPreview, 14, 116, 104, 32);
        _soundChoose = new FlatButton { Text = "Datei wählen…", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _soundChoose.Click += (_, _) => ChooseSoundFile();
        Place(_soundCard, _soundChoose, 126, 116, 138, 32);
        _soundDefault = new FlatButton { Text = "Standard", Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _soundDefault.Click += (_, _) => { _host.Settings.ClipSoundPath = string.Empty; _host.MarkSettingsDirty(); _soundCard.Invalidate(); };
        Place(_soundCard, _soundDefault, 272, 116, 90, 32);
        _soundCard.Painter = PaintSoundCard;

        // Overlay
        _overlayToggle = new ToggleSwitch();
        _overlayToggle.CheckedChanged += (_, _) => { if (_loading) return; _host.Settings.OverlayEnabled = _overlayToggle.Checked; _host.MarkSettingsDirty(); _overlayCard.Invalidate(); };
        Place(_overlayCard, _overlayToggle, 14, 38, 36, 20);
        _overlayTextBox = new TextBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase, MaxLength = 40 };
        _overlayTextBox.TextChanged += (_, _) => { if (_loading) return; _host.Settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox.Text) ? "Clipped!" : _overlayTextBox.Text.Trim(); _host.MarkSettingsDirty(); };
        Place(_overlayCard, _overlayTextBox, 14, 68, 230, 27);
        _overlayPreview = new FlatButton { Text = "Vorschau", Icon = AppIcon.Play, IconSize = 12, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _overlayPreview.Click += (_, _) => { _host.Settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox.Text) ? "Clipped!" : _overlayTextBox.Text.Trim(); _host.ShowOverlay(); };
        Place(_overlayCard, _overlayPreview, 512, 64, 120, 32);
        _overlayCard.Painter = PaintOverlayCard;

        // Allgemein
        _autostartToggle = new ToggleSwitch();
        _autostartToggle.CheckedChanged += (_, _) => { if (_loading) return; _host.Settings.AutostartWithWindows = _autostartToggle.Checked; MainForm.ApplyAutostart(_autostartToggle.Checked); _host.MarkSettingsDirty(); _generalCard.Invalidate(); };
        Place(_generalCard, _autostartToggle, 14, 38, 36, 20);
        _encoderTest = new FlatButton { Text = "Encoder erneut testen", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _encoderTest.Click += async (_, _) => await TestEncodersAsync();
        Place(_generalCard, _encoderTest, 14, 98, 184, 34);
        _rebuildIndex = new FlatButton { Text = "Index neu aus MKVs", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, Font = Theme.FontButtonSmall };
        _rebuildIndex.Click += async (_, _) => await RebuildIndexAsync();
        Place(_generalCard, _rebuildIndex, 206, 98, 184, 34);
        _generalCard.Painter = PaintGeneralCard;

        // Setup
        _setupButton = new FlatButton { Text = "Setup-Assistent erneut öffnen", Icon = AppIcon.Refresh, IconSize = 14, Style = ButtonStyle.Dark, Radius = 10, Font = Theme.FontButtonSmall };
        _setupButton.Click += (_, _) => _host.OpenSetupAssistant(0);
        Place(_setupCard, _setupButton, 14, 70, 260, 36);
        _setupCard.Painter = PaintSetupCard;

        RefreshFromSettings();
    }

    private static DrawCard MakeCard(string title)
    {
        return new DrawCard
        {
            FillColor = Theme.Card,
            BorderColor = Theme.Border,
            Radius = 15,
            Painter = (g, c) => TextRenderer.DrawText(g, title, Theme.FontSection, new Rectangle(Theme.S(c, 14), Theme.S(c, 10), c.Width - Theme.S(c, 28), Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter)
        };
    }

    private static void Place(DrawCard card, Control child, int x, int y, int w, int h)
    {
        child.BackColor = Theme.Card;
        card.Controls.Add(child);
        void Apply()
        {
            if (child.IsDisposed) return;
            child.Bounds = new Rectangle(Theme.S(card, x), Theme.S(card, y), Theme.S(card, w), Theme.S(card, h));
        }
        card.Layout += (_, _) => Apply();
        card.HandleCreated += (_, _) => card.BeginInvoke(new Action(Apply));
    }

    // ---------- Karten-Layout ----------
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_storageCard is null) return;
        int pad = Theme.S(this, 16), top = Theme.S(this, 8), gap = Theme.S(this, 8), colGap = Theme.S(this, 14);
        int colW = (Width - pad * 2 - colGap) / 2;
        int lx = pad, rx = pad + colW + colGap;
        int y = top;
        _storageCard.Bounds = new Rectangle(lx, y, colW, Theme.S(this, 144)); y += _storageCard.Height + gap;
        _hotkeyCard.Bounds = new Rectangle(lx, y, colW, Theme.S(this, 132)); y += _hotkeyCard.Height + gap;
        _soundCard.Bounds = new Rectangle(lx, y, colW, Theme.S(this, 160));
        y = top;
        _overlayCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 132)); y += _overlayCard.Height + gap;
        _generalCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 148)); y += _generalCard.Height + gap;
        _setupCard.Bounds = new Rectangle(rx, y, colW, Theme.S(this, 120));
    }

    // ---------- Karten-Zeichnung ----------
    private void PaintStorageCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        TextRenderer.DrawText(g, "Datenordner:  " + AppPaths.DataDir, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 32), c.Width - pad * 2, Theme.S(c, 18)), Theme.Text, Theme.LeftCenter);
        TextRenderer.DrawText(g, _statsText, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 52), c.Width - pad * 2, Theme.S(c, 18)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Installation und Daten sind getrennt; Bibliothek = flacher clips\\-Ordner mit MKVs (+ library.db als Cache).", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 74), c.Width - pad * 2, Theme.S(c, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintHotkeyCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        string current = "Aktuell: " + _host.HotkeyDisplay;
        TextRenderer.DrawText(g, current, Theme.FontLabel, new Rectangle(pad, Theme.S(c, 32), c.Width - pad * 2, Theme.S(c, 20)), Theme.Accent, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Strg", Theme.FontSmall, new Rectangle(Theme.S(c, 198), Theme.S(c, 64), Theme.S(c, 50), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Alt", Theme.FontSmall, new Rectangle(Theme.S(c, 308), Theme.S(c, 64), Theme.S(c, 40), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Umschalt", Theme.FontSmall, new Rectangle(Theme.S(c, 402), Theme.S(c, 64), Theme.S(c, 70), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Gilt global – auch wenn ClipStudio nicht im Vordergrund ist. F9 ist Standard.", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 104), c.Width - pad * 2, Theme.S(c, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintSoundCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        var s = _host.Settings;
        TextRenderer.DrawText(g, "Beim Clippen abspielen (F9)", Theme.FontSmall, new Rectangle(Theme.S(c, 56), Theme.S(c, 34), Theme.S(c, 300), Theme.S(c, 26)), Theme.Text, Theme.LeftCenter);
        string file = string.IsNullOrWhiteSpace(s.ClipSoundPath) ? "Eingebauter Sound: sanfter Pop" : "Eigene Datei: " + Path.GetFileName(s.ClipSoundPath);
        Color fc = !string.IsNullOrWhiteSpace(s.ClipSoundPath) && !File.Exists(s.ClipSoundPath) ? Theme.Amber : Theme.TextMuted;
        if (!string.IsNullOrWhiteSpace(s.ClipSoundPath) && !File.Exists(s.ClipSoundPath)) file = "Eigene Datei fehlt – es wird der eingebaute Sound verwendet: " + Path.GetFileName(s.ClipSoundPath);
        TextRenderer.DrawText(g, file, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 62), c.Width - pad * 2, Theme.S(c, 18)), fc, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Lautstärke", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 88), Theme.S(c, 80), Theme.S(c, 22)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, s.ClipSoundVolume + " %", Theme.FontLabel, new Rectangle(Theme.S(c, 302), Theme.S(c, 88), Theme.S(c, 54), Theme.S(c, 22)), s.ClipSoundEnabled ? Theme.Text : Theme.TextDim, Theme.RightCenter);
        TextRenderer.DrawText(g, "WAV/MP3/OGG; PC-Audio wird für die Sounddauer stummgeschaltet.", Theme.FontTiny, new Rectangle(Theme.S(c, 374), Theme.S(c, 118), c.Width - Theme.S(c, 374) - pad, Theme.S(c, 30)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    private void PaintOverlayCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        TextRenderer.DrawText(g, "Kurzes „Clipped!“-Overlay nach F9 (Standard: aus)", Theme.FontSmall, new Rectangle(Theme.S(c, 56), Theme.S(c, 34), c.Width - Theme.S(c, 56) - pad, Theme.S(c, 26)), Theme.Text, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Text:", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 66), Theme.S(c, 30), Theme.S(c, 30)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Klick-durchlässig, TopMost, ohne Game-Hook – nur ein kleines visuelles Feedback.", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 102), c.Width - pad * 2, Theme.S(c, 18)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintGeneralCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        TextRenderer.DrawText(g, "Mit Windows starten (Autostart)", Theme.FontSmall, new Rectangle(Theme.S(c, 56), Theme.S(c, 34), Theme.S(c, 300), Theme.S(c, 26)), Theme.Text, Theme.LeftCenter);
        bool ff = !string.IsNullOrEmpty(_host.FfmpegPath) && File.Exists(_host.FfmpegPath);
        string ffText = ff ? "FFmpeg: " + _host.FfmpegPath : "FFmpeg fehlt – Video/Export nicht verfügbar (bitte FFmpeg installieren).";
        TextRenderer.DrawText(g, ffText, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 64), c.Width - pad * 2, Theme.S(c, 18)), ff ? Theme.TextMuted : Theme.Amber, Theme.LeftCenter);
        TextRenderer.DrawText(g, _generalStatus, Theme.FontTiny, new Rectangle(Theme.S(c, 398), Theme.S(c, 56), c.Width - Theme.S(c, 398) - pad, Theme.S(c, 36)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        if (!string.IsNullOrEmpty(_rebuildStatus))
            TextRenderer.DrawText(g, _rebuildStatus, Theme.FontTiny, new Rectangle(Theme.S(c, 398), Theme.S(c, 100), c.Width - Theme.S(c, 398) - pad, Theme.S(c, 34)), Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    private void PaintSetupCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14);
        TextRenderer.DrawText(g, "Datenordner, Quellen, Qualität, Hotkey, Sound & Overlay noch einmal durchgehen.", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 32), c.Width - pad * 2, Theme.S(c, 18)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "ClipStudio 2.0 · Schema 1 · Bibliothek wird nur aus MKV-Tags aufgebaut.", Theme.FontTiny, new Rectangle(Theme.S(c, 286), Theme.S(c, 70), c.Width - Theme.S(c, 286) - pad, Theme.S(c, 36)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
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
        foreach (var c in new[] { _hotkeyCard, _soundCard, _overlayCard, _generalCard, _storageCard, _setupCard }) c.Invalidate();
    }

    public void UpdateStorageInfo()
    {
        try
        {
            var clips = _host.Library.GetAll();
            long bytes = clips.Sum(c => c.SizeBytes);
            _statsText = $"{clips.Count} Clip(s) · {UiFormat.FileSize(bytes)} · {_host.Library.ClipsDir}";
        }
        catch { _statsText = "Bibliothek: " + _host.Library.ClipsDir; }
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
        if (_host.TryUpdateHotkey(mods, key))
        {
            RefreshFromSettings();
            _host.SetToast("Hotkey gesetzt: " + _host.HotkeyDisplay, ToastKind.Info, 3);
        }
    }

    private void PreviewSound()
    {
        _host.Settings.ClipSoundEnabled = _soundToggle.Checked;
        _host.Settings.ClipSoundVolume = _soundVolume.Value;
        if (_host.Settings.ClipSoundVolume <= 0)
        {
            _host.SetToast("Lautstärke ist 0 % – bitte erhöhen.", ToastKind.Warning, 3);
            return;
        }
        _host.ClipSound.Play(_host.Settings, preview: true);
    }

    private void ChooseSoundFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Clip-Sound wählen",
            Filter = "Audio (*.wav;*.mp3;*.ogg;*.flac;*.m4a)|*.wav;*.mp3;*.ogg;*.flac;*.m4a|Alle Dateien (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _host.Settings.ClipSoundPath = dlg.FileName;
        _host.MarkSettingsDirty();
        _soundCard.Invalidate();
        _host.SetToast("Clip-Sound: " + Path.GetFileName(dlg.FileName), ToastKind.Info, 3);
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo { FileName = AppPaths.DataDir, UseShellExecute = true });
        }
        catch (Exception ex) { _host.SetToast("Datenordner konnte nicht geöffnet werden: " + ex.Message, ToastKind.Warning, 4); }
    }

    private async Task TestEncodersAsync()
    {
        if (string.IsNullOrWhiteSpace(_host.FfmpegPath) || !File.Exists(_host.FfmpegPath))
        {
            _generalStatus = "FFmpeg fehlt.";
            _generalCard.Invalidate();
            return;
        }
        _encoderTest.Enabled = false;
        _generalStatus = "Teste Encoder (AMF/NVENC/QSV/Software) …";
        _generalCard.Invalidate();
        try
        {
            var avail = await Task.Run(() => EncoderDetector.GetAvailable(_host.FfmpegPath, forceRefresh: true));
            string hw = string.Join(", ", avail.Where(a => a.Hardware).Select(a => a.Name));
            string sw = string.Join(", ", avail.Where(a => !a.Hardware).Select(a => a.Name));
            _generalStatus = "Hardware: " + (string.IsNullOrEmpty(hw) ? "keine" : hw) + " | Software: " + sw;
            _host.CapturePageControl?.RefreshEncoderInfo();
            _host.SetToast("Encoder-Test abgeschlossen.", ToastKind.Info, 3);
        }
        catch (Exception ex)
        {
            _generalStatus = "Encoder-Test fehlgeschlagen: " + ex.Message;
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
            _host.SetToast("Bitte während der Aufnahme nicht den Index neu aufbauen.", ToastKind.Warning, 4);
            return;
        }
        var r = MessageBox.Show(this, "Bibliotheks-Index vollständig aus den MKV-Dateien neu aufbauen?", "Index neu aufbauen", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        _rebuildIndex.Enabled = false;
        _rebuildStatus = "Baue Index neu auf …";
        _generalCard.Invalidate();
        try
        {
            var res = await Task.Run(() => _host.Library.RebuildAsync());
            _rebuildStatus = $"Fertig: {res.TotalFiles} MKVs gelesen, {res.Errors} Fehler.";
            _host.LibraryPageControl?.ReloadFromLibrary();
            UpdateStorageInfo();
            _host.SetToast("Bibliotheks-Index neu aufgebaut.", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            _rebuildStatus = "Fehler: " + ex.Message;
        }
        finally
        {
            _rebuildIndex.Enabled = true;
            _generalCard.Invalidate();
        }
    }
}
