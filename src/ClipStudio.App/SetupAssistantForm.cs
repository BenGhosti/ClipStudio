using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// Setup-Assistent: läuft beim ersten Start (nach dem Installer) und ist später über die Einstellungen
/// erneut aufrufbar. Richtet Datenordner, Quellen, Video/Qualität, Hotkey, Clip-Sound und Overlay ein.
/// </summary>
internal sealed class SetupAssistantForm : Form
{
    private static readonly int[] ClipSecondsList = [30, 60, 120, 180, 300, 600, 900, 1200, 1800, 2700, 3600, 5400, 7200];
    private static readonly string[] ClipLabels = ["0:30 Min", "1 Min", "2 Min", "3 Min", "5 Min (Standard)", "10 Min", "15 Min", "20 Min", "30 Min", "45 Min", "1 Stunde", "1,5 Stunden", "2 Stunden"];
    private static readonly int[] AudioKbpsList = [96, 128, 160, 192, 256];
    private static readonly string[] StepTitles =
    [
        "Willkommen & Datenordner",
        "Audio- und Videoquellen",
        "Video, Qualität & Clip-Länge",
        "Hotkey, Clip-Sound & Overlay",
        "Zusammenfassung"
    ];

    private readonly AppSettings _settings;
    private readonly List<MonitorInfo> _monitors;
    private readonly bool _isFirstRun;
    private readonly string _ffmpegPath;
    private string _dataDir;
    private int _step;
    private bool _built;

    private Panel _content = null!;
    private Label _headerLabel = null!;
    private Label _stepLabel = null!;
    private FlatButton _backButton = null!, _nextButton = null!, _cancelButton = null!;

    // Schritt 0
    private TextBox? _dataDirBox;
    private Label? _dataDirInfo;
    // Schritt 1
    private List<DeviceInfo>? _micDevices;
    private DropdownBox? _micBox;
    private ToggleSwitch? _micToggle, _discordToggle, _pcToggle, _videoToggle;
    private readonly List<(MonitorInfo Monitor, ToggleSwitch Toggle)> _monToggles = [];
    // Schritt 2
    private DropdownBox? _codecBox, _encoderBox, _presetBox, _fpsBox, _clipBox, _audioCodecBox, _audioRateBox;
    private NumericStepper? _customBitrate;
    private Label? _qualityLabel, _encoderLabel;
    // Schritt 3
    private DropdownBox? _hotkeyBox;
    private ToggleSwitch? _hkCtrl, _hkAlt, _hkShift, _soundToggle, _overlayToggle, _autostartToggle;
    private GainSlider? _soundVolume;
    private TextBox? _overlayTextBox;
    private Label? _hotkeyPreview;

    public string SelectedDataDir => _dataDir;
    public AppSettings ResultSettings => _settings;

    public SetupAssistantForm(string dataDir, AppSettings settings, List<MonitorInfo> monitors, bool isFirstRun, int initialStep = 0)
    {
        _dataDir = string.IsNullOrWhiteSpace(dataDir) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ClipStudioData") : dataDir;
        _settings = settings.Clone();
        _monitors = monitors;
        _isFirstRun = isFirstRun;
        _step = Math.Clamp(initialStep, 0, StepTitles.Length - 1);
        _ffmpegPath = FfmpegLocator.Find() ?? string.Empty;

        AutoScaleMode = AutoScaleMode.None;
        Text = isFirstRun ? "ClipStudio – Einrichtung" : "ClipStudio – Setup-Assistent";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* egal */ }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_built) return;
        _built = true;
        ClientSize = new Size(Theme.S(this, 760), Theme.S(this, 590));
        ApplyWindowTheme();

        var logo = new Panel { BackColor = Theme.Bg };
        Controls.Add(logo);
        _headerLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.Text, Font = new Font(Theme.FontFamilySemibold, 16f, FontStyle.Regular, GraphicsUnit.Point), AutoEllipsis = true, Bounds = new Rectangle(Theme.S(this, 78), Theme.S(this, 16), Theme.S(this, 660), Theme.S(this, 30)) };
        Controls.Add(_headerLabel);
        _stepLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, Bounds = new Rectangle(Theme.S(this, 78), Theme.S(this, 46), Theme.S(this, 660), Theme.S(this, 20)) };
        Controls.Add(_stepLabel);
        logo.Paint += (_, pe) => Theme.DrawLogo(pe.Graphics, new RectangleF(Theme.S(this, 24), Theme.S(this, 18), Theme.S(this, 40), Theme.S(this, 40)));

        _content = new Panel { BackColor = Theme.Bg, Bounds = new Rectangle(Theme.S(this, 24), Theme.S(this, 82), Theme.S(this, 712), Theme.S(this, 448)) };
        Controls.Add(_content);

        _backButton = new FlatButton { Text = "Zurück", Style = ButtonStyle.Dark, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 24), Theme.S(this, 536), Theme.S(this, 120), Theme.S(this, 38)) };
        _backButton.Click += (_, _) => GoBack();
        Controls.Add(_backButton);
        _nextButton = new FlatButton { Text = "Weiter", Icon = AppIcon.Play, IconSize = 12, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 610), Theme.S(this, 536), Theme.S(this, 126), Theme.S(this, 38)) };
        _nextButton.Click += (_, _) => GoNext();
        Controls.Add(_nextButton);
        _cancelButton = new FlatButton { Text = "Abbrechen", Style = ButtonStyle.Ghost, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 492), Theme.S(this, 536), Theme.S(this, 108), Theme.S(this, 38)) };
        _cancelButton.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(_cancelButton);
        BuildStep();
    }

    private void ApplyWindowTheme()
    {
        try { int dark = 1; _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { /* egal */ }
    }

    private Label AddLabel(Control parent, string text, int x, int y, int w, int h, Font? font = null, Color? color = null, ContentAlignment align = ContentAlignment.MiddleLeft)
    {
        var l = new Label
        {
            Text = text, BackColor = Theme.Bg, ForeColor = color ?? Theme.TextMuted, Font = font ?? Theme.FontBase,
            TextAlign = align, AutoEllipsis = true,
            Bounds = new Rectangle(Theme.S(this, x), Theme.S(this, y), Theme.S(this, w), Theme.S(this, h))
        };
        parent.Controls.Add(l);
        return l;
    }

    private static int S(Control c, int px) => Theme.S(c, px);

    private void BuildStep()
    {
        _headerLabel.Text = StepTitles[_step];
        _stepLabel.Text = $"Schritt {_step + 1} von {StepTitles.Length}" + (_isFirstRun ? " · Nach dem Installer" : " · Einrichtung erneut öffnen");
        _cancelButton.Visible = _step == 0;
        _backButton.Enabled = _step > 0;
        _nextButton.Text = _step == StepTitles.Length - 1 ? "Fertig" : "Weiter";
        _nextButton.Icon = _step == StepTitles.Length - 1 ? AppIcon.Check : AppIcon.Play;
        _content.SuspendLayout();
        foreach (Control c in _content.Controls.Cast<Control>().ToList()) c.Dispose();
        _content.Controls.Clear();
        _monToggles.Clear();
        switch (_step)
        {
            case 0: BuildStepWelcome(); break;
            case 1: BuildStepSources(); break;
            case 2: BuildStepQuality(); break;
            case 3: BuildStepFeedback(); break;
            case 4: BuildStepSummary(); break;
        }
        _content.ResumeLayout(true);
    }

    private RoundedPanel AddCard(int x, int y, int w, int h)
    {
        var card = new RoundedPanel
        {
            FillColor = Theme.Card, BorderColor = Theme.Border, Radius = 15,
            Bounds = new Rectangle(Theme.S(this, x), Theme.S(this, y), Theme.S(this, w), Theme.S(this, h))
        };
        _content.Controls.Add(card);
        return card;
    }

    private Label AddCardLabel(Control card, string text, int x, int y, int w, int h, Font? font = null, Color? color = null)
    {
        var label = new Label
        {
            Text = text, BackColor = Theme.Card, ForeColor = color ?? Theme.TextMuted, Font = font ?? Theme.FontSmall,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            Bounds = new Rectangle(Theme.S(card, x), Theme.S(card, y), Theme.S(card, w), Theme.S(card, h))
        };
        card.Controls.Add(label);
        return label;
    }

    // ---------------- Schritt 0 ----------------
    private void BuildStepWelcome()
    {
        var card = AddCard(0, 0, 712, 300);
        AddCardLabel(card, "Willkommen bei ClipStudio", 20, 16, 660, 30, new Font(Theme.FontFamilySemibold, 14f, FontStyle.Regular, GraphicsUnit.Point), Theme.Text);
        AddCardLabel(card, "ClipStudio nimmt Audio (Mikrofon, Discord, PC) und optional Video (ein oder mehrere Monitore als getrennte Videospuren) auf.\n" +
                           "Der Clip-Puffer liegt im RAM und wird mit dem Hotkey (Standard F9) als Master-MKV gespeichert. Standardmodus nach dem Start: Aus.\n" +
                           "Installation und Datenordner sind getrennt – der Datenordner ist frei wählbar und kann später einfach mitverschoben werden.",
            20, 54, 670, 76, Theme.FontSmall, Theme.TextMuted);
        AddCardLabel(card, "Datenordner (Bibliothek, Einstellungen, Cache, Logs)", 20, 146, 400, 22, Theme.FontLabel, Theme.Text);
        _dataDirBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase,
            Text = _dataDir, Bounds = new Rectangle(Theme.S(card, 20), Theme.S(card, 174), Theme.S(card, 540), Theme.S(card, 28)),
            ReadOnly = true
        };
        card.Controls.Add(_dataDirBox);
        var choose = new FlatButton { Text = "Ordner wählen…", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Bounds = new Rectangle(Theme.S(card, 570), Theme.S(card, 174), Theme.S(card, 122), Theme.S(card, 28)) };
        choose.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Datenordner für ClipStudio wählen (wird angelegt, falls nicht vorhanden)", UseDescriptionForTitle = true, SelectedPath = Directory.Exists(_dataDirBox!.Text) ? _dataDirBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ShowNewFolderButton = true };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _dataDirBox.Text = dlg.SelectedPath;
                UpdateDataDirInfo();
            }
        };
        card.Controls.Add(choose);
        AddCardLabel(card, "", 20, 212, 670, 46, Theme.FontSmall, Theme.TextMuted);
        _dataDirInfo = card.Controls[^1] as Label;
        UpdateDataDirInfo();
        AddCardLabel(card, "Die fertigen Clips liegen später als einzelne Master-MKV im Unterordner clips\\. Es gibt keine JSON-Dateien pro Clip;\nalle Metadaten (Titel, Aufnahmezeit, Spuren, Medal-UUID …) stehen als Tags in der MKV. library.db ist nur ein Cache.",
            20, 264, 670, 34, Theme.FontTiny, Theme.TextDim);
    }

    private void UpdateDataDirInfo()
    {
        if (_dataDirBox == null || _dataDirInfo == null) return;
        string dir = _dataDirBox.Text.Trim();
        string info;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(dir));
            string free = "";
            if (!string.IsNullOrEmpty(root) && new DriveInfo(root).IsReady) free = " · " + UiFormat.FileSize(new DriveInfo(root).AvailableFreeSpace) + " frei";
            int existing = Directory.Exists(Path.Combine(dir, "clips")) ? Directory.GetFiles(Path.Combine(dir, "clips"), "*.mkv").Length : 0;
            info = existing > 0 ? $"Vorhandene Bibliothek erkannt: {existing} MKV-Clip(s) – wird beim Start aus den MKV-Tags eingelesen.{free}" : $"Neuer Datenordner – wird angelegt.{free}";
        }
        catch (Exception ex) { info = "Pfad ungültig: " + ex.Message; }
        _dataDirInfo.Text = info;
        _dataDirInfo.ForeColor = info.StartsWith("Pfad ungültig") ? Theme.Amber : Theme.TextMuted;
    }

    // ---------------- Schritt 1 ----------------
    private void BuildStepSources()
    {
        _micDevices = AudioEngine.GetCaptureDevices();
        var audioCard = AddCard(0, 0, 712, 206);
        AddCardLabel(audioCard, "AUDIOQUELLEN", 18, 12, 400, 18, Theme.FontSection, Theme.TextMuted);
        AddCardLabel(audioCard, "Mikrofon", 18, 44, 100, 26, Theme.FontLabel, Theme.Text);
        _micBox = new DropdownBox { BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(audioCard, 122), Theme.S(audioCard, 44), Theme.S(audioCard, 400), Theme.S(audioCard, 27)) };
        if (_micDevices.Count == 0) _micBox.SetItems(["Kein Mikrofon gefunden"], 0);
        else
        {
            int sel = 0;
            var labels = new List<string>();
            for (int i = 0; i < _micDevices.Count; i++)
            {
                labels.Add(_micDevices[i].IsDefault ? _micDevices[i].Name + "  ·  Standard" : _micDevices[i].Name);
                if (!string.IsNullOrWhiteSpace(_settings.MicDeviceId) && string.Equals(_micDevices[i].Id, _settings.MicDeviceId, StringComparison.OrdinalIgnoreCase)) sel = i;
                else if (string.IsNullOrWhiteSpace(_settings.MicDeviceId) && _micDevices[i].IsDefault) sel = i;
            }
            _micBox.SetItems(labels, sel);
        }
        _micBox.Enabled = _micDevices.Count > 0;
        audioCard.Controls.Add(_micBox);
        _micToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.MicEnabled && _micDevices.Count > 0, Enabled = _micDevices.Count > 0, Bounds = new Rectangle(Theme.S(audioCard, 540), Theme.S(audioCard, 48), Theme.S(audioCard, 36), Theme.S(audioCard, 20)) };
        audioCard.Controls.Add(_micToggle);
        AddCardLabel(audioCard, _micDevices.Count > 0 ? "aktiv" : "kein Gerät", 584, 44, 110, 27, Theme.FontSmall, Theme.TextMuted);
        _discordToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.DiscordEnabled, Bounds = new Rectangle(Theme.S(audioCard, 18), Theme.S(audioCard, 90), Theme.S(audioCard, 36), Theme.S(audioCard, 20)) };
        audioCard.Controls.Add(_discordToggle);
        AddCardLabel(audioCard, "Discord (automatisch, getrennte Spur – wird auch nachträglich erkannt)", 64, 86, 600, 26, Theme.FontSmall, Theme.Text);
        _pcToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.PcEnabled, Bounds = new Rectangle(Theme.S(audioCard, 18), Theme.S(audioCard, 128), Theme.S(audioCard, 36), Theme.S(audioCard, 20)) };
        audioCard.Controls.Add(_pcToggle);
        AddCardLabel(audioCard, "PC-Audio (alle anderen Apps & Systemtöne, ohne Discord)", 64, 124, 600, 26, Theme.FontSmall, Theme.Text);
        AddCardLabel(audioCard, "Die Lautstärke-Regler für den Mix findest du nach der Einrichtung auf der Aufnahme-Seite.", 18, 164, 670, 22, Theme.FontTiny, Theme.TextDim);

        var videoCard = AddCard(0, 216, 712, 218);
        AddCardLabel(videoCard, "VIDEO & MONITORE", 18, 12, 400, 18, Theme.FontSection, Theme.TextMuted);
        _videoToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.Video.Enabled && _monitors.Count > 0, Enabled = _monitors.Count > 0, Bounds = new Rectangle(Theme.S(videoCard, 18), Theme.S(videoCard, 46), Theme.S(videoCard, 36), Theme.S(videoCard, 20)) };
        videoCard.Controls.Add(_videoToggle);
        AddCardLabel(videoCard, "Video aufnehmen (kann jederzeit auf der Aufnahme-Seite umgeschaltet werden)", 64, 42, 620, 26, Theme.FontSmall, Theme.Text);
        int my = 82;
        foreach (var m in _monitors)
        {
            bool isSel = _settings.Video.MonitorIndices.Contains(m.Index) || (_settings.Video.MonitorIndices.Count == 0 && m.IsPrimary);
            var t = new ToggleSwitch { BackColor = Theme.Card, Checked = isSel, Bounds = new Rectangle(Theme.S(videoCard, 40), Theme.S(videoCard, my + 2), Theme.S(videoCard, 36), Theme.S(videoCard, 20)) };
            videoCard.Controls.Add(t);
            _monToggles.Add((m, t));
            AddCardLabel(videoCard, $"{m.Label}  ·  {m.Width}×{m.Height}{(m.IsPrimary ? "  (Hauptmonitor)" : "")}", 86, my - 2, 590, 27, Theme.FontSmall, Theme.Text);
            my += 30;
        }
        if (_monitors.Count == 0) AddCardLabel(videoCard, "Keine Monitore gefunden – Video bleibt deaktiviert.", 42, 84, 600, 24, Theme.FontSmall, Theme.Amber);
        AddCardLabel(videoCard, "Mehrere Monitore = mehrere getrennte Videospuren in derselben Master-MKV. Auto-Titel = Monitore (Hauptmonitor, Monitor 2, …).", 18, 184, 670, 22, Theme.FontTiny, Theme.TextDim);
        _videoToggle.CheckedChanged += (_, _) => UpdateVideoToggles();
        UpdateVideoToggles();
    }

    private void UpdateVideoToggles()
    {
        bool on = _videoToggle?.Checked == true;
        foreach (var r in _monToggles) r.Toggle.Enabled = on;
    }

    // ---------------- Schritt 2 ----------------
    private void BuildStepQuality()
    {
        var card = AddCard(0, 0, 712, 380);
        AddCardLabel(card, "VIDEO-CODEC & QUALITÄT", 18, 12, 500, 18, Theme.FontSection, Theme.TextMuted);
        _encoderLabel = AddCardLabel(card, "Encoder: wird geprüft …", 360, 12, 334, 18, Theme.FontTiny, Theme.TextMuted);
        _encoderLabel.TextAlign = ContentAlignment.MiddleRight;

        DropdownBox MakeDd(int x, int y, int w, string[] items, int sel)
        {
            var dd = new DropdownBox { BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(card, x), Theme.S(card, y), Theme.S(card, w), Theme.S(card, 27)) };
            dd.SetItems(items, sel);
            card.Controls.Add(dd);
            return dd;
        }
        AddCardLabel(card, "Codec", 18, 44, 46, 27, Theme.FontSmall, Theme.TextMuted);
        _codecBox = MakeDd(66, 44, 140, ["H.264", "H.265 / HEVC", "AV1"], (int)_settings.Video.Codec);
        AddCardLabel(card, "Encoder", 222, 44, 58, 27, Theme.FontSmall, Theme.TextMuted);
        _encoderBox = MakeDd(282, 44, 136, ["Automatisch", "Hardware", "Software"], (int)_settings.Video.EncoderMode);
        AddCardLabel(card, "Qualität", 434, 44, 56, 27, Theme.FontSmall, Theme.TextMuted);
        _presetBox = MakeDd(494, 44, 200, ["Platzsparend", "Ausgewogen (Standard)", "Hohe Qualität", "Benutzerdefiniert"], (int)_settings.Video.Preset);
        AddCardLabel(card, "Custom-Bitrate", 18, 82, 96, 27, Theme.FontSmall, Theme.TextMuted);
        _customBitrate = new NumericStepper { BackColor = Theme.Card, Minimum = 1, Maximum = 100, Step = 0.5, Format = "0.#", Bounds = new Rectangle(Theme.S(card, 116), Theme.S(card, 82), Theme.S(card, 130), Theme.S(card, 27)) };
        _customBitrate.SetValueSilent(_settings.Video.CustomBitrateMbps);
        card.Controls.Add(_customBitrate);
        AddCardLabel(card, "Mbit/s", 252, 82, 50, 27, Theme.FontSmall, Theme.TextMuted);
        AddCardLabel(card, "FPS", 318, 82, 32, 27, Theme.FontSmall, Theme.TextMuted);
        _fpsBox = MakeDd(352, 82, 94, ["30 fps", "60 fps"], _settings.Video.Fps >= 45 ? 1 : 0);

        AddCardLabel(card, "Clip-Länge (F9)", 18, 120, 100, 27, Theme.FontSmall, Theme.TextMuted);
        int ci = Array.IndexOf(ClipSecondsList, _settings.ClipLengthSeconds); if (ci < 0) ci = 4;
        _clipBox = MakeDd(120, 120, 170, ClipLabels, ci);
        AddCardLabel(card, "Audio-Codec", 310, 120, 84, 27, Theme.FontSmall, Theme.TextMuted);
        _audioCodecBox = MakeDd(396, 120, 140, ["Opus (klein)", "AAC (kompatibel)", "FLAC (verlustfrei)"], (int)_settings.Video.AudioCodec);
        int bi = Array.IndexOf(AudioKbpsList, _settings.Video.AudioBitrateKbps); if (bi < 0) bi = 1;
        _audioRateBox = MakeDd(544, 120, 150, ["96 kbit/s", "128 kbit/s", "160 kbit/s", "192 kbit/s", "256 kbit/s"], bi);

        _qualityLabel = AddCardLabel(card, "", 20, 164, 672, 54, Theme.FontLabel, Theme.Text);
        _qualityLabel.TextAlign = ContentAlignment.TopLeft;
        AddCardLabel(card, "Die Ampel bewertet die Bitrate pro Pixel/Frame (grün = sinnvoll, gelb = grenzwertig, rot = nicht empfohlen).\n" +
                            "Master-MKV: Video wird kopiert + 4 Audiospuren (Mix, Mikrofon, Discord, PC-Audio). „Ausgewogen“ ist Standard.\n" +
                            "RAM-Verbrauch: Video- und Audio-Puffer liegen im RAM – keine SSD-Dauerschreiblast. Puffergröße = Clip-Länge.",
            20, 232, 672, 66, Theme.FontSmall, Theme.TextMuted);
        AddCardLabel(card, "Hinweis: Opus ist am platzsparendsten; AAC ist breiter kompatibel; FLAC ist verlustfrei (größer).", 20, 310, 672, 22, Theme.FontTiny, Theme.TextDim);

        void Refresh()
        {
            if (_qualityLabel == null) return;
            bool compress = _presetBox!.SelectedIndex != 3;
            _customBitrate!.Enabled = !compress;
            _customBitrate.Invalidate();
            var (w, h) = (1920, 1080);
            // Bei Video deaktiviert zählt trotzdem die spätere Einstellung; Qualität wird für 1080p60 bewertet.
            int fps = _fpsBox!.SelectedIndex == 0 ? 30 : 60;
            var codec = (VideoCodecKind)_codecBox!.SelectedIndex;
            var preset = (QualityPreset)_presetBox.SelectedIndex;
            double mbps = QualityAdvisor.GetBitrateMbps(codec, preset, (int)Math.Round(_customBitrate.Value), w, h, fps);
            var qa = QualityAdvisor.Evaluate(codec, w, h, fps, mbps, AudioKbpsList[_audioRateBox!.SelectedIndex], (AudioCodecKind)_audioCodecBox!.SelectedIndex, ClipSecondsList[_clipBox!.SelectedIndex]);
            Color col = qa.Rating switch { QualityRating.Green => Theme.Green, QualityRating.Yellow => Theme.Amber, _ => Theme.Red };
            string word = qa.Rating switch { QualityRating.Green => "SINNVOLL", QualityRating.Yellow => "GRENZWERTIG", _ => "NICHT EMPFOHLEN" };
            _qualityLabel.ForeColor = col;
            _qualityLabel.Text = $"{word} – {qa.Text}\n{qa.Summary}  ·  Richtwert 1080p @ {fps} fps";
        }
        _codecBox.SelectedIndexChanged += (_, _) => Refresh();
        _encoderBox.SelectedIndexChanged += (_, _) => { Refresh(); _ = UpdateEncoderLabelAsync(); };
        _presetBox.SelectedIndexChanged += (_, _) => Refresh();
        _fpsBox.SelectedIndexChanged += (_, _) => Refresh();
        _clipBox.SelectedIndexChanged += (_, _) => Refresh();
        _audioCodecBox.SelectedIndexChanged += (_, _) => { _audioRateBox!.Enabled = _audioCodecBox.SelectedIndex != 2; Refresh(); };
        _audioRateBox.SelectedIndexChanged += (_, _) => Refresh();
        _customBitrate.ValueChanged += (_, _) => Refresh();
        _audioRateBox.Enabled = _audioCodecBox.SelectedIndex != 2;
        Refresh();
        _ = UpdateEncoderLabelAsync();
    }

    private async Task UpdateEncoderLabelAsync()
    {
        if (_encoderLabel == null || IsDisposed) return;
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
        {
            _encoderLabel.Text = "FFmpeg fehlt – Video nicht verfügbar";
            _encoderLabel.ForeColor = Theme.Amber;
            return;
        }
        var codec = (VideoCodecKind)Math.Clamp(_codecBox?.SelectedIndex ?? 1, 0, 2);
        var mode = (EncoderMode)Math.Clamp(_encoderBox?.SelectedIndex ?? 0, 0, 2);
        _encoderLabel.Text = "Encoder: wird geprüft …";
        _encoderLabel.ForeColor = Theme.TextMuted;
        try
        {
            var choice = await Task.Run(() => EncoderDetector.Resolve(_ffmpegPath, codec, mode));
            if (IsDisposed || _encoderLabel == null) return;
            _encoderLabel.Text = $"Encoder: {choice.DisplayName} ({(choice.Hardware ? "Hardware" : "Software")})";
            _encoderLabel.ForeColor = choice.Hardware ? Theme.Green : Theme.TextMuted;
        }
        catch (Exception ex)
        {
            if (IsDisposed || _encoderLabel == null) return;
            _encoderLabel.Text = "Encoder: " + ex.Message;
            _encoderLabel.ForeColor = Theme.Amber;
        }
    }

    // ---------------- Schritt 3 ----------------
    private void BuildStepFeedback()
    {
        var hkCard = AddCard(0, 0, 712, 126);
        AddCardLabel(hkCard, "GLOBALER HOTKEY (CLIP SPEICHERN)", 18, 12, 500, 18, Theme.FontSection, Theme.TextMuted);
        AddCardLabel(hkCard, "Taste", 18, 48, 46, 27, Theme.FontSmall, Theme.TextMuted);
        _hotkeyBox = new DropdownBox { BackColor = Theme.Card, Bounds = new Rectangle(Theme.S(hkCard, 66), Theme.S(hkCard, 48), Theme.S(hkCard, 110), Theme.S(hkCard, 27)) };
        int ki = 0;
        for (int i = 0; i < HotkeyHelper.Keys.Length; i++) if (HotkeyHelper.Keys[i].Vk == _settings.HotkeyKey) ki = i;
        _hotkeyBox.SetItems(HotkeyHelper.Keys.Select(k => k.Label), ki);
        hkCard.Controls.Add(_hotkeyBox);
        _hkCtrl = new ToggleSwitch { BackColor = Theme.Card, Checked = (_settings.HotkeyModifiers & HotkeyHelper.ModControl) != 0, Bounds = new Rectangle(Theme.S(hkCard, 198), Theme.S(hkCard, 52), Theme.S(hkCard, 36), Theme.S(hkCard, 20)) };
        hkCard.Controls.Add(_hkCtrl);
        AddCardLabel(hkCard, "Strg", 238, 48, 40, 27, Theme.FontSmall, Theme.Text);
        _hkAlt = new ToggleSwitch { BackColor = Theme.Card, Checked = (_settings.HotkeyModifiers & HotkeyHelper.ModAlt) != 0, Bounds = new Rectangle(Theme.S(hkCard, 286), Theme.S(hkCard, 52), Theme.S(hkCard, 36), Theme.S(hkCard, 20)) };
        hkCard.Controls.Add(_hkAlt);
        AddCardLabel(hkCard, "Alt", 326, 48, 34, 27, Theme.FontSmall, Theme.Text);
        _hkShift = new ToggleSwitch { BackColor = Theme.Card, Checked = (_settings.HotkeyModifiers & HotkeyHelper.ModShift) != 0, Bounds = new Rectangle(Theme.S(hkCard, 368), Theme.S(hkCard, 52), Theme.S(hkCard, 36), Theme.S(hkCard, 20)) };
        hkCard.Controls.Add(_hkShift);
        AddCardLabel(hkCard, "Umschalt", 408, 48, 66, 27, Theme.FontSmall, Theme.Text);
        _hotkeyPreview = AddCardLabel(hkCard, "", 490, 48, 204, 27, Theme.FontLabel, Theme.Accent);
        AddCardLabel(hkCard, "Gilt global (auch im Spiel). Belegung wird beim Übernehmen geprüft – falls belegt, anderen wählen.", 18, 88, 670, 22, Theme.FontTiny, Theme.TextDim);

        var soundCard = AddCard(0, 134, 712, 124);
        AddCardLabel(soundCard, "CLIP-SOUND (BEIM CLIPPEN)", 18, 12, 500, 18, Theme.FontSection, Theme.TextMuted);
        _soundToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.ClipSoundEnabled, Bounds = new Rectangle(Theme.S(soundCard, 18), Theme.S(soundCard, 48), Theme.S(soundCard, 36), Theme.S(soundCard, 20)) };
        soundCard.Controls.Add(_soundToggle);
        AddCardLabel(soundCard, "Kurzen Bestätigungston beim Speichern abspielen (eingebauter Pop oder eigene Datei – Datei später in den Einstellungen wählbar)", 64, 44, 630, 26, Theme.FontSmall, Theme.Text);
        AddCardLabel(soundCard, "Lautstärke", 18, 86, 84, 22, Theme.FontSmall, Theme.TextMuted);
        _soundVolume = new GainSlider { BackColor = Theme.Card, AccentColor = Theme.Accent, Minimum = 0, Maximum = 100, Bounds = new Rectangle(Theme.S(soundCard, 108), Theme.S(soundCard, 86), Theme.S(soundCard, 280), Theme.S(soundCard, 22)) };
        _soundVolume.SetValueSilent(_settings.ClipSoundVolume);
        soundCard.Controls.Add(_soundVolume);
        var pct = AddCardLabel(soundCard, _settings.ClipSoundVolume + " %", 394, 86, 60, 22, Theme.FontLabel, Theme.Text);
        _soundVolume.ValueChanged += (_, _) => pct.Text = _soundVolume.Value + " %";
        AddCardLabel(soundCard, "Die PC-Audio-Aufnahme wird für die Sounddauer kurz stummgeschaltet, damit der Ton nicht im Clip landet.", 472, 46, 222, 54, Theme.FontTiny, Theme.TextDim);

        var ovCard = AddCard(0, 266, 712, 124);
        AddCardLabel(ovCard, "OVERLAY (TOGGLEBAR)", 18, 12, 500, 18, Theme.FontSection, Theme.TextMuted);
        _overlayToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.OverlayEnabled, Bounds = new Rectangle(Theme.S(ovCard, 18), Theme.S(ovCard, 48), Theme.S(ovCard, 36), Theme.S(ovCard, 20)) };
        ovCard.Controls.Add(_overlayToggle);
        AddCardLabel(ovCard, "Kurzes „Clipped!“-Overlay oben rechts einblenden (Standard: aus)", 64, 44, 420, 26, Theme.FontSmall, Theme.Text);
        AddCardLabel(ovCard, "Text:", 20, 84, 40, 28, Theme.FontSmall, Theme.TextMuted);
        _overlayTextBox = new TextBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase, MaxLength = 40, Text = _settings.OverlayText, Bounds = new Rectangle(Theme.S(ovCard, 64), Theme.S(ovCard, 84), Theme.S(this, 240), Theme.S(ovCard, 27)) };
        ovCard.Controls.Add(_overlayTextBox);
        AddCardLabel(ovCard, "Klick-durchlässig, TopMost, ohne Game-Hook/Overlay-Injection – kein Eingriff ins Spiel.", 316, 84, 380, 28, Theme.FontTiny, Theme.TextDim);

        // Autostart-Karte kompakt unten anhängen
        var auto = AddCard(0, 398, 712, 48);
        _autostartToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = _settings.AutostartWithWindows, Bounds = new Rectangle(Theme.S(auto, 18), Theme.S(auto, 14), Theme.S(auto, 36), Theme.S(auto, 20)) };
        auto.Controls.Add(_autostartToggle);
        AddCardLabel(auto, "ClipStudio automatisch mit Windows starten (Standard: aus; Aufnahme startet trotzdem nicht von allein)", 64, 10, 630, 26, Theme.FontSmall, Theme.Text);

        void UpdatePreview()
        {
            if (_hotkeyPreview == null) return;
            uint mods = 0;
            if (_hkCtrl!.Checked) mods |= HotkeyHelper.ModControl;
            if (_hkAlt!.Checked) mods |= HotkeyHelper.ModAlt;
            if (_hkShift!.Checked) mods |= HotkeyHelper.ModShift;
            _hotkeyPreview.Text = "Hotkey: " + HotkeyHelper.Format(mods, HotkeyHelper.KeyForLabel(_hotkeyBox!.SelectedItem ?? "F9"));
        }
        _hotkeyBox.SelectedIndexChanged += (_, _) => UpdatePreview();
        _hkCtrl.CheckedChanged += (_, _) => UpdatePreview();
        _hkAlt.CheckedChanged += (_, _) => UpdatePreview();
        _hkShift.CheckedChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    // ---------------- Schritt 4 ----------------
    private void BuildStepSummary()
    {
        var card = AddCard(0, 0, 712, 380);
        AddCardLabel(card, "Alles bereit", 20, 16, 660, 30, new Font(Theme.FontFamilySemibold, 14f, FontStyle.Regular, GraphicsUnit.Point), Theme.Text);
        var s = _settings;
        string sources = $"Mikrofon: {(s.MicEnabled ? "an" : "aus")} · Discord: {(s.DiscordEnabled ? "an" : "aus")} · PC-Audio: {(s.PcEnabled ? "an" : "aus")}";
        string monitors = s.Video.Enabled
            ? (_monitors.Where(m => s.Video.MonitorIndices.Contains(m.Index)).Select(m => m.Label).DefaultIfEmpty("kein Monitor").Aggregate((a, b) => a + " + " + b))
            : "Video aus";
        string text =
            $"Datenordner: {_dataDir}\n" +
            $"Quellen: {sources}\n" +
            $"Video: {(s.Video.Enabled ? "an" : "aus")} · Monitore: {monitors} · {s.Video.Fps} fps\n" +
            $"Qualität: {QualityAdvisor.CodecDisplayName(s.Video.Codec)} · {QualityAdvisor.PresetDisplayName(s.Video.Preset)} · Clip-Länge {CaptureCard.FormatMinSec((long)s.ClipLengthSeconds * AudioConst.SampleRate)} · Audio {QualityAdvisor.AudioCodecDisplayName(s.Video.AudioCodec)}\n" +
            $"Hotkey: {HotkeyHelper.Format(s.HotkeyModifiers, s.HotkeyKey)} · Clip-Sound: {(s.ClipSoundEnabled ? "an (" + s.ClipSoundVolume + " %)" : "aus")} · Overlay: {(s.OverlayEnabled ? "an „" + s.OverlayText + "“" : "aus")} · Autostart: {(s.AutostartWithWindows ? "an" : "aus")}\n" +
            $"FFmpeg: {(string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath) ? "nicht gefunden (Audio geht, Video/Export benötigen FFmpeg)" : _ffmpegPath)}";
        AddCardLabel(card, text, 20, 60, 672, 172, Theme.FontSmall, Theme.Text);
        AddCardLabel(card, "Standardmodus nach dem Start ist „Aus“ – du wählst auf der Aufnahme-Seite „Clip-Puffer“ oder „Daueraufnahme“ und startest dann.\n" +
                            "Der Puffer läuft im RAM; F9 speichert die letzten Minuten als eine Master-MKV (Video + 4 Audiospuren + Metadaten-Tags).\n" +
                            "Teilen/Export (Spuren neu mischen, MP4/MKV) und Medal-Import (Clips\\ + Edits\\) findest du in der Bibliothek bzw. auf der Import-Seite.\n" +
                            "Alle Einstellungen kannst du später über „Einstellungen“ oder diesen Setup-Assistenten ändern.",
            20, 246, 672, 116, Theme.FontSmall, Theme.TextMuted);
    }

    // ---------------- Navigation ----------------
    private bool SaveCurrentStep()
    {
        switch (_step)
        {
            case 0:
                string dir = _dataDirBox?.Text.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(dir))
                {
                    MessageBox.Show(this, "Bitte einen Datenordner wählen.", "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                try
                {
                    dir = Path.GetFullPath(dir);
                    Directory.CreateDirectory(dir);
                    string probe = Path.Combine(dir, ".clipstudio_write_test_" + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(probe, "ok"); File.Delete(probe);
                    _dataDir = dir;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Datenordner ist nicht beschreibbar:\n" + ex.Message, "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                _dataDirBox!.Text = _dataDir;
                return true;
            case 1:
                _settings.MicEnabled = _micToggle?.Checked == true && _micDevices is { Count: > 0 };
                _settings.DiscordEnabled = _discordToggle?.Checked == true;
                _settings.PcEnabled = _pcToggle?.Checked == true;
                int mi = _micBox?.SelectedIndex ?? -1;
                if (_micDevices is { Count: > 0 } && mi >= 0 && mi < _micDevices.Count) _settings.MicDeviceId = _micDevices[mi].Id;
                _settings.Video.Enabled = _videoToggle?.Checked == true && _monitors.Count > 0;
                _settings.Video.MonitorIndices = _monToggles.Where(r => r.Toggle.Checked && r.Toggle.Enabled).Select(r => r.Monitor.Index).ToList();
                if (_settings.Video.Enabled && _settings.Video.MonitorIndices.Count == 0 && _monitors.Count > 0)
                    _settings.Video.MonitorIndices.Add(_monitors.FirstOrDefault(m => m.IsPrimary)?.Index ?? _monitors[0].Index);
                if (_settings.MicEnabled || _settings.DiscordEnabled || _settings.PcEnabled || _settings.Video.Enabled) return true;
                MessageBox.Show(this, "Bitte mindestens eine Audio- oder Videoquelle aktivieren.", "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            case 2:
                _settings.Video.Codec = (VideoCodecKind)Math.Clamp(_codecBox!.SelectedIndex, 0, 2);
                _settings.Video.EncoderMode = (EncoderMode)Math.Clamp(_encoderBox!.SelectedIndex, 0, 2);
                _settings.Video.Preset = (QualityPreset)Math.Clamp(_presetBox!.SelectedIndex, 0, 3);
                _settings.Video.CustomBitrateMbps = (int)Math.Round(_customBitrate!.Value);
                _settings.Video.Fps = _fpsBox!.SelectedIndex == 0 ? 30 : 60;
                _settings.ClipLengthSeconds = ClipSecondsList[Math.Clamp(_clipBox!.SelectedIndex, 0, ClipSecondsList.Length - 1)];
                _settings.Video.ClipLengthSeconds = _settings.ClipLengthSeconds;
                _settings.Video.AudioCodec = (AudioCodecKind)Math.Clamp(_audioCodecBox!.SelectedIndex, 0, 2);
                _settings.Video.AudioBitrateKbps = AudioKbpsList[Math.Clamp(_audioRateBox!.SelectedIndex, 0, AudioKbpsList.Length - 1)];
                return true;
            case 3:
                uint mods = 0;
                if (_hkCtrl!.Checked) mods |= HotkeyHelper.ModControl;
                if (_hkAlt!.Checked) mods |= HotkeyHelper.ModAlt;
                if (_hkShift!.Checked) mods |= HotkeyHelper.ModShift;
                _settings.HotkeyModifiers = mods;
                _settings.HotkeyKey = HotkeyHelper.KeyForLabel(_hotkeyBox!.SelectedItem ?? "F9");
                _settings.ClipSoundEnabled = _soundToggle!.Checked;
                _settings.ClipSoundVolume = _soundVolume!.Value;
                _settings.OverlayEnabled = _overlayToggle!.Checked;
                _settings.OverlayText = string.IsNullOrWhiteSpace(_overlayTextBox!.Text) ? "Clipped!" : _overlayTextBox.Text.Trim();
                _settings.AutostartWithWindows = _autostartToggle!.Checked;
                return true;
            default:
                return true;
        }
    }

    private void GoNext()
    {
        if (!SaveCurrentStep()) return;
        if (_step == StepTitles.Length - 1)
        {
            _settings.SetupCompleted = true;
            _settings.Normalize();
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        _step++;
        BuildStep();
    }

    private void GoBack()
    {
        if (_step == 0) return;
        if (!SaveCurrentStep()) return;
        _step--;
        BuildStep();
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
