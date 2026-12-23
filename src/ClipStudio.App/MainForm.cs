using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

internal sealed class MainForm : Form
{
    private enum ToastKind { Info, Warning, Error }

    private const int HotkeyId = 0x4353;
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkF9 = 0x78;

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly AudioEngine _engine = new();
    private readonly AppSettings _settings;
    private readonly string? _ffmpegPath;
    private readonly bool _ffmpegAvailable;
    private Icon? _appIcon;
    private NotifyIcon? _trayIcon;
    private ContextMenuStrip? _trayMenu;
    private ToolStripMenuItem? _trayStartStopItem;
    private ToolStripMenuItem? _traySplitItem;

    private readonly StatusPill _statusPill;
    private readonly TrackCard[] _trackCards = new TrackCard[3];
    private readonly SettingsCard _settingsCard;
    private readonly RecordingCard _recordingCard;
    private readonly ClipListPanel _clipList;

    private readonly List<ClipResult> _clips = [];
    private readonly List<DeviceInfo> _micDevices = [];
    private string _outputDir = string.Empty;

    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer _monitorTimer = new() { Interval = 1500 };
    private readonly System.Windows.Forms.Timer _saveSettingsTimer = new() { Interval = 500 };

    private bool _isRecording;
    private bool _busyStarting;
    private bool _busyStopping;
    private bool _monitorBusy;
    private bool _discordSwitching;
    private bool _formReady;
    private bool _closingAfterStop;
    private bool _saveSettingsPending;

    private string? _hotkeyText = "F9";
    private uint _hotkeyModifiers;
    private bool _hotkeyRegistered;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private float _pulsePhase;

    private string? _toastText;
    private ToastKind _toastKind = ToastKind.Info;
    private DateTime _toastUntilUtc;
    private bool _toastWasVisible;

    private string _freeSpaceText = string.Empty;
    private DateTime _lastFreeSpaceCheckUtc = DateTime.MinValue;

    public MainForm()
    {
        _settings = AppSettings.Load();
        _ffmpegPath = FfmpegLocator.Find();
        _ffmpegAvailable = !string.IsNullOrWhiteSpace(_ffmpegPath);
        _outputDir = _settings.OutputDirectory;

        Text = "ClipStudio – Audioclips für Mikrofon, Discord & PC";
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        MinimumSize = new Size(Theme.S(this, 1080), Theme.S(this, 642));
        ClientSize = new Size(Theme.S(this, 1168), Theme.S(this, 628));
        try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { _appIcon = null; }
        if (_appIcon != null) Icon = _appIcon;

        LoadMicDevices();

        _statusPill = new StatusPill();
        Controls.Add(_statusPill);

        _trackCards[(int)TrackKind.Mic] = new TrackCard(TrackKind.Mic);
        _trackCards[(int)TrackKind.Discord] = new TrackCard(TrackKind.Discord);
        _trackCards[(int)TrackKind.Pc] = new TrackCard(TrackKind.Pc);
        foreach (var card in _trackCards) Controls.Add(card);

        _settingsCard = new SettingsCard();
        Controls.Add(_settingsCard);

        _recordingCard = new RecordingCard();
        Controls.Add(_recordingCard);

        _clipList = new ClipListPanel();
        Controls.Add(_clipList);

        InitializeUiFromSettings();
        WireUiEvents();
        WireEngineEvents();
        InitializeTray();

        _uiTimer.Tick += OnUiTick;
        _monitorTimer.Tick += OnMonitorTick;
        _saveSettingsTimer.Tick += (_, _) =>
        {
            _saveSettingsTimer.Stop();
            PersistSettingsNow();
        };
        _uiTimer.Start();
        _monitorTimer.Start();
    }

    private void LoadMicDevices()
    {
        _micDevices.Clear();
        _micDevices.AddRange(AudioEngine.GetCaptureDevices());
    }

    private void InitializeUiFromSettings()
    {
        // Audioquellen
        var mic = _trackCards[(int)TrackKind.Mic];
        var discord = _trackCards[(int)TrackKind.Discord];
        var pc = _trackCards[(int)TrackKind.Pc];

        var micLabels = new List<string>();
        int selectedMic = 0;
        for (int i = 0; i < _micDevices.Count; i++)
        {
            var d = _micDevices[i];
            micLabels.Add(d.IsDefault ? d.Name + "  ·  Standard" : d.Name);
            if (!string.IsNullOrWhiteSpace(_settings.MicDeviceId) && string.Equals(d.Id, _settings.MicDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                selectedMic = i;
            }
            else if (string.IsNullOrWhiteSpace(_settings.MicDeviceId) && d.IsDefault)
            {
                selectedMic = i;
            }
        }
        if (!string.IsNullOrWhiteSpace(_settings.MicDeviceId) && selectedMic == 0 && _micDevices.Count > 0 && !string.Equals(_micDevices[0].Id, _settings.MicDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            // Gespeichertes Gerät nicht mehr vorhanden -> Standardgerät verwenden
            int def = _micDevices.FindIndex(d => d.IsDefault);
            selectedMic = def >= 0 ? def : 0;
        }

        mic.SetDevices(micLabels, _micDevices.Count > 0 ? selectedMic : 0);
        mic.InitializeState(_settings.MicEnabled && _micDevices.Count > 0, _settings.MicGain);
        discord.SetInfo("Wird gesucht …", Theme.TextMuted, false);
        discord.InitializeState(_settings.DiscordEnabled, _settings.DiscordGain);
        pc.SetInfo("Alle anderen Apps & Systemtöne", Theme.TextMuted, false);
        pc.InitializeState(_settings.PcEnabled, _settings.PcGain);

        ApplyGains();

        _settingsCard.InitializeOptions(_settings.ClipLengthSeconds, _settings.CreateMultitrackMkv, _settings.SaveStemWavs, _ffmpegAvailable, _outputDir);
        _recordingCard.SetClipLength((long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate);
        _recordingCard.SetIdleState();

        // Letzte Clips laden
        _clips.Clear();
        var keptEntries = new List<ClipHistoryEntry>();
        foreach (var entry in _settings.RecentClips)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(entry.FolderPath) || !Directory.Exists(entry.FolderPath)) continue;
                _clips.Add(entry.ToResult());
                keptEntries.Add(entry);
            }
            catch
            {
                // defekten Eintrag ignorieren
            }
        }
        var ordered = _clips.OrderByDescending(c => c.StartedAt).Take(40).ToList();
        _clips.Clear();
        _clips.AddRange(ordered);
        _settings.RecentClips = keptEntries.OrderByDescending(e => e.StartedAt).Take(40).ToList();
        _clipList.SetClips(_clips);

        UpdateStatusPill("Bereit", Theme.TextMuted, false);
        try { if (!string.IsNullOrWhiteSpace(_outputDir)) Directory.CreateDirectory(_outputDir); } catch { /* wird beim Start gemeldet */ }
    }

    private void WireUiEvents()
    {
        foreach (var card in _trackCards)
        {
            card.EnabledChangedByUser += (_, _) =>
            {
                ApplyGains();
                MarkSettingsDirty();
            };
            card.GainChanged += (_, _) =>
            {
                ApplyGains();
                MarkSettingsDirty();
            };
        }

        _trackCards[(int)TrackKind.Mic].DeviceChanged += (_, _) =>
        {
            SyncSettingsFromUi();
            MarkSettingsDirty();
        };

        _settingsCard.ClipLengthChanged += (_, _) =>
        {
            _recordingCard.SetClipLength((long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate);
            UpdateTrayState();
            MarkSettingsDirty();
        };
        _settingsCard.OptionsChanged += (_, _) => MarkSettingsDirty();
        _settingsCard.ChangeOutputDirRequested += (_, _) => ChooseOutputDirectory();
        _settingsCard.OpenOutputDirRequested += (_, _) => OpenOutputDirectory();

        _recordingCard.StartStopClicked += async (_, _) => await ToggleRecordingAsync();
        _recordingCard.SplitClicked += (_, _) => SaveReplayClip();

        _clipList.PlayRequested += PlayClip;
        _clipList.OpenFolderRequested += OpenClipFolder;
    }

    private void WireEngineEvents()
    {
        _engine.ClipFinalized += result => RunOnUi(() => HandleClipFinalized(result));
        _engine.ClipFailed += (title, ex) => RunOnUi(() => HandleClipFailed(title, ex));
        _engine.Notice += notice => RunOnUi(() => HandleEngineNotice(notice));
    }

    private void InitializeTray()
    {
        _trayMenu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = Theme.CardAlt,
            ForeColor = Theme.Text,
            Font = Theme.FontBase,
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Padding = new Padding(0, Theme.S(this, 4), 0, Theme.S(this, 4))
        };

        var openItem = MakeTrayItem("ClipStudio öffnen");
        openItem.Font = Theme.FontButton;
        openItem.Click += (_, _) => ShowFromTray();

        _trayStartStopItem = MakeTrayItem("Aufnahme starten");
        _trayStartStopItem.Click += (_, _) => _ = ToggleRecordingAsync();

        _traySplitItem = MakeTrayItem("Letzte 5 Min speichern");
        _traySplitItem.Click += (_, _) => SaveReplayClip();

        var exitItem = MakeTrayItem("Beenden");
        exitItem.Click += (_, _) => Close();

        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(_trayStartStopItem);
        _trayMenu.Items.Add(_traySplitItem);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _appIcon ?? SystemIcons.Application,
            Text = "ClipStudio",
            Visible = true,
            ContextMenuStrip = _trayMenu
        };
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
        UpdateTrayState();
    }

    private ToolStripMenuItem MakeTrayItem(string text)
    {
        return new ToolStripMenuItem(text)
        {
            AutoSize = false,
            Height = Theme.S(this, 30),
            Width = Theme.S(this, 220),
            Font = Theme.FontBase,
            ForeColor = Theme.Text,
            Padding = new Padding(Theme.S(this, 12), 0, Theme.S(this, 12), 0),
            TextAlign = ContentAlignment.MiddleLeft
        };
    }

    private void UpdateTrayState()
    {
        if (_trayIcon == null) return;
        bool busy = _busyStarting || _busyStopping;
        if (_trayStartStopItem != null)
        {
            _trayStartStopItem.Text = _isRecording ? "Aufnahme beenden" : "Aufnahme starten";
            _trayStartStopItem.Enabled = !busy;
        }
        if (_traySplitItem != null)
        {
            _traySplitItem.Enabled = _isRecording && !_busyStopping;
            _traySplitItem.Text = "Letzte " + RecordingCard.FormatCompact((long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate) + " speichern (F9)";
        }
        _trayIcon.Text = _isRecording ? "ClipStudio – Daueraufnahme läuft" : "ClipStudio – Audioclips";
    }

    private void ShowFromTray()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(this);
        int targetW = Math.Min(Theme.S(this, 1184), wa.Width - Theme.S(this, 16));
        int targetH = Math.Min(Theme.S(this, 668), wa.Height - Theme.S(this, 12));
        Bounds = new Rectangle(wa.Left + (wa.Width - targetW) / 2, wa.Top + (wa.Height - targetH) / 2, targetW, targetH);

        _formReady = true;
        LayoutUi();
        UpdateDiscordCard(ProcessDetector.FindDiscord(), switching: false);
        UpdateFreeSpace();
        UpdateTrayState();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowTheme();
        RegisterHotkey();
    }



    private void ApplyWindowTheme()
    {
        try
        {
            int dark = 1;
            _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            _ = DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
            int caption = ToColorRef(Theme.Bg);
            _ = DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
            int textColor = ToColorRef(Theme.Text);
            _ = DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int));
            int border = ToColorRef(Theme.Bg);
            _ = DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
        }
        catch
        {
            // Ältere Windows-Versionen: Standard-Titelleiste verwenden
        }
    }

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private void RegisterHotkey()
    {
        if (_hotkeyRegistered) return;
        if (RegisterHotKey(Handle, HotkeyId, ModNoRepeat, VkF9))
        {
            _hotkeyRegistered = true;
            _hotkeyModifiers = 0;
            _hotkeyText = "F9";
        }
        else if (RegisterHotKey(Handle, HotkeyId, ModNoRepeat | ModControl | ModShift, VkF9))
        {
            _hotkeyRegistered = true;
            _hotkeyModifiers = ModControl | ModShift;
            _hotkeyText = "Strg+Umschalt+F9";
        }
        else
        {
            _hotkeyRegistered = false;
            _hotkeyModifiers = 0;
            _hotkeyText = null;
            Log.Warn("Globaler Hotkey konnte nicht registriert werden.");
        }
        _recordingCard.HotkeyBadge = _hotkeyRegistered ? _hotkeyText : null;
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam.ToInt64() == HotkeyId)
        {
            if (_isRecording && !_busyStopping)
            {
                SaveReplayClip();
            }
            return;
        }
        base.WndProc(ref m);
    }

    private void UnregisterHotkey()
    {
        if (!_hotkeyRegistered) return;
        try { UnregisterHotKey(Handle, HotkeyId); } catch { /* egal */ }
        _hotkeyRegistered = false;
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        float dt = (float)Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.0, 0.25);
        _lastTickUtc = now;

        if (_isRecording && !_busyStopping)
        {
            var status = _engine.GetLiveStatus();
            if (status.IsRunning)
            {
                _recordingCard.UpdateStatus(status);
                _pulsePhase = (_pulsePhase + dt * 1.15f) % 1f;
                _statusPill.SetPulse(_pulsePhase);
            }
        }
        else if (_busyStarting || _busyStopping)
        {
            _pulsePhase = (_pulsePhase + dt * 1.15f) % 1f;
            _statusPill.SetPulse(_pulsePhase);
        }

        var meters = _engine.ConsumeMeters();
        for (int t = 0; t < 3; t++)
        {
            _trackCards[t].SetMeter(meters.MeterPeak[t]);
        }
        if (_isRecording && !_busyStopping)
        {
            _recordingCard.AddWavePeaks(meters.WavePeak[0], meters.WavePeak[1], meters.WavePeak[2]);
        }

        bool toastVisible = _toastText != null && now < _toastUntilUtc;
        if (_toastWasVisible && !toastVisible)
        {
            _toastWasVisible = false;
            Invalidate();
        }
        else if (toastVisible)
        {
            _toastWasVisible = true;
        }

        if ((now - _lastFreeSpaceCheckUtc).TotalSeconds > 5.0)
        {
            UpdateFreeSpace();
        }
    }

    private async void OnMonitorTick(object? sender, EventArgs e)
    {
        if (!_formReady || _monitorBusy || IsDisposed) return;
        _monitorBusy = true;
        try
        {
            var info = ProcessDetector.FindDiscord();
            if (IsDisposed || !IsHandleCreated) return;

            if (!_discordSwitching)
            {
                UpdateDiscordCard(info, switching: false);
            }

            if (_isRecording && !_busyStarting && !_busyStopping && !_discordSwitching)
            {
                int? currentPid = _engine.DiscordPid;
                if ((info?.Pid) != currentPid)
                {
                    _discordSwitching = true;
                    UpdateDiscordCard(info, switching: true);
                    try
                    {
                        bool ok = await _engine.SwitchDiscordTargetAsync(info);
                        if (ok && !IsDisposed)
                        {
                            if (info != null)
                            {
                                SetToast($"Discord verbunden ({info.DisplayName}.exe, PID {info.Pid}).", ToastKind.Info, 4);
                            }
                            else
                            {
                                SetToast("Discord beendet – PC-Audio wird ab jetzt ohne Discord erfasst.", ToastKind.Info, 4);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Discord-Umstellung fehlgeschlagen", ex);
                        SetToast("Discord-Quelle konnte nicht aktualisiert werden.", ToastKind.Warning, 5);
                    }
                    finally
                    {
                        _discordSwitching = false;
                    }

                    if (!IsDisposed)
                    {
                        UpdateDiscordCard(ProcessDetector.FindDiscord(), switching: false);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Discord-Überwachung fehlgeschlagen", ex);
        }
        finally
        {
            _monitorBusy = false;
        }
    }

    private void UpdateDiscordCard(DiscordProcessInfo? info, bool switching)
    {
        var card = _trackCards[(int)TrackKind.Discord];
        if (switching)
        {
            card.SetInfo("Verbinde mit Discord …", Theme.Amber, true, Theme.Amber);
        }
        else if (info != null)
        {
            card.SetInfo($"Erkannt · {info.DisplayName}.exe · PID {info.Pid}", Theme.TextMuted, true, Theme.Green);
        }
        else
        {
            card.SetInfo("Nicht gestartet – Spur bleibt stumm", Theme.Amber, true, Theme.Amber);
        }
    }

    private void ApplyGains()
    {
        var mic = _trackCards[(int)TrackKind.Mic];
        var discord = _trackCards[(int)TrackKind.Discord];
        var pc = _trackCards[(int)TrackKind.Pc];
        _engine.SetGains(
            mic.IsTrackEnabled ? mic.GainPercent / 100f : 0f,
            discord.IsTrackEnabled ? discord.GainPercent / 100f : 0f,
            pc.IsTrackEnabled ? pc.GainPercent / 100f : 0f);
    }

    private void SyncSettingsFromUi()
    {
        var mic = _trackCards[(int)TrackKind.Mic];
        var discord = _trackCards[(int)TrackKind.Discord];
        var pc = _trackCards[(int)TrackKind.Pc];

        _settings.OutputDirectory = _outputDir;
        _settings.ClipLengthSeconds = _settingsCard.SelectedClipSeconds;
        _settings.MicEnabled = mic.IsTrackEnabled;
        _settings.DiscordEnabled = discord.IsTrackEnabled;
        _settings.PcEnabled = pc.IsTrackEnabled;
        _settings.MicGain = mic.GainPercent;
        _settings.DiscordGain = discord.GainPercent;
        _settings.PcGain = pc.GainPercent;

        int micIdx = mic.SelectedDeviceIndex;
        if (_micDevices.Count > 0 && micIdx >= 0 && micIdx < _micDevices.Count)
        {
            _settings.MicDeviceId = _micDevices[micIdx].Id;
        }
        // Bei fehlendem FFmpeg die MKV-Präferenz nicht dauerhaft ausschalten.
        _settings.CreateMultitrackMkv = _ffmpegAvailable ? _settingsCard.MkvEnabled : true;
        _settings.SaveStemWavs = _settingsCard.StemsEnabled;
    }

    private void MarkSettingsDirty()
    {
        _saveSettingsPending = true;
        _saveSettingsTimer.Stop();
        _saveSettingsTimer.Start();
    }

    private void PersistSettingsNow()
    {
        SyncSettingsFromUi();
        _settings.Save();
        _saveSettingsPending = false;
    }

    private async Task ToggleRecordingAsync()
    {
        if (_busyStarting || _busyStopping) return;
        if (_isRecording) await StopRecordingAsync();
        else await StartRecordingAsync();
    }

    private async Task StartRecordingAsync()
    {
        if (_isRecording || _busyStarting || _busyStopping) return;

        var mic = _trackCards[(int)TrackKind.Mic];
        var discord = _trackCards[(int)TrackKind.Discord];
        var pc = _trackCards[(int)TrackKind.Pc];

        if (!mic.IsTrackEnabled && !discord.IsTrackEnabled && !pc.IsTrackEnabled)
        {
            SetToast("Bitte mindestens eine Audioquelle aktivieren.", ToastKind.Warning, 4);
            return;
        }
        if (mic.IsTrackEnabled && _micDevices.Count == 0)
        {
            SetToast("Kein Mikrofon gefunden – bitte Mikrofon deaktivieren oder ein Gerät anschließen.", ToastKind.Warning, 5);
            return;
        }

        SyncSettingsFromUi();
        try
        {
            Directory.CreateDirectory(_outputDir);
        }
        catch (Exception ex)
        {
            ShowStartError("Der Speicherort ist nicht verfügbar", ex);
            return;
        }

        int micIndex = mic.SelectedDeviceIndex;
        string? micId = micIndex >= 0 && micIndex < _micDevices.Count ? _micDevices[micIndex].Id : null;

        var cap = new CaptureOptions
        {
            MicEnabled = mic.IsTrackEnabled,
            DiscordEnabled = discord.IsTrackEnabled,
            PcEnabled = pc.IsTrackEnabled,
            MicDeviceId = micId,
            ClipLengthFrames = (long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate
        };
        var outOpt = new OutputOptions
        {
            OutputDirectory = _outputDir,
            CreateMultitrackMkv = _settingsCard.MkvEnabled,
            SaveStemWavs = _settingsCard.StemsEnabled,
            FfmpegPath = _ffmpegPath
        };

        _busyStarting = true;
        _recordingCard.SetClipLength(cap.ClipLengthFrames);
        _recordingCard.SetStartingState();
        _settingsCard.SetLocked(true);
        foreach (var card in _trackCards) card.SetRecordingLocked(true);
        UpdateStatusPill("Startet …", Theme.Amber, true);
        UpdateTrayState();
        Invalidate();

        try
        {
            ApplyGains();
            await _engine.StartAsync(cap, outOpt);

            _busyStarting = false;
            _isRecording = true;
            _lastTickUtc = DateTime.UtcNow;
            _recordingCard.SetRecordingState();
            UpdateStatusPill("Daueraufnahme läuft", Theme.Red, true);
            if (!HasActiveWarningToast())
            {
                SetToast($"Daueraufnahme gestartet – F9 speichert die letzten {RecordingCard.FormatMinSec(cap.ClipLengthFrames)} Min.", ToastKind.Info, 4);
            }
            UpdateTrayState();
            Log.Info("UI: Daueraufnahme gestartet");
        }
        catch (Exception ex)
        {
            _busyStarting = false;
            _isRecording = false;
            _recordingCard.SetIdleState();
            _settingsCard.SetLocked(false);
            foreach (var card in _trackCards) card.SetRecordingLocked(false);
            UpdateStatusPill("Bereit", Theme.TextMuted, false);
            UpdateTrayState();
            ShowStartError("Aufnahme konnte nicht gestartet werden", ex);
        }
    }

    private async Task StopRecordingAsync()
    {
        if (!_isRecording || _busyStopping) return;

        _busyStopping = true;
        _recordingCard.SetStoppingState();
        UpdateStatusPill("Speichere Clip …", Theme.Amber, true);
        UpdateTrayState();
        Invalidate();

        bool hadError = false;
        try
        {
            await _engine.StopAsync();
        }
        catch (Exception ex)
        {
            hadError = true;
            Log.Error("Fehler beim Beenden der Aufnahme", ex);
            SetToast("Fehler beim Beenden der Aufnahme: " + ex.Message, ToastKind.Error, 8);
        }
        finally
        {
            _busyStopping = false;
            _isRecording = false;
            _recordingCard.SetIdleState();
            _settingsCard.SetLocked(false);
            foreach (var card in _trackCards) card.SetRecordingLocked(false);
            ApplyGains();
            UpdateStatusPill("Bereit", Theme.TextMuted, false);
            UpdateTrayState();
            MarkSettingsDirty();
            UpdateFreeSpace();
            if (!hadError && !HasActiveWarningToast())
            {
                SetToast("Daueraufnahme beendet.", ToastKind.Info, 4);
            }
            Log.Info("UI: Daueraufnahme beendet");
        }
    }

    private void SaveReplayClip()
    {
        if (!_isRecording || _busyStopping) return;
        long len = (long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate;
        bool ok = _engine.SaveReplayClipNow();
        if (ok)
        {
            SetToast($"Speichere die letzten {RecordingCard.FormatMinSec(len)} Min – die Daueraufnahme läuft weiter.", ToastKind.Info, 3);
        }
        else
        {
            SetToast("Noch zu kurz – die Aufnahme läuft erst seit weniger als einer halben Sekunde.", ToastKind.Warning, 2.5);
        }
    }

    private void HandleClipFinalized(ClipResult result)
    {
        _clips.Insert(0, result);
        if (_clips.Count > 40) _clips.RemoveRange(40, _clips.Count - 40);
        _clipList.SetClips(_clips);

        _settings.RecentClips.Insert(0, ClipHistoryEntry.FromResult(result));
        if (_settings.RecentClips.Count > 40) _settings.RecentClips.RemoveRange(40, _settings.RecentClips.Count - 40);
        try { _settings.Save(); } catch (Exception ex) { Log.Warn("Verlauf konnte nicht gespeichert werden", ex); }

        _lastFreeSpaceCheckUtc = DateTime.MinValue;
        UpdateFreeSpace();

        if (!string.IsNullOrWhiteSpace(result.Warning))
        {
            SetToast("Clip gespeichert, aber: " + result.Warning, ToastKind.Warning, 9);
        }
        else
        {
            SetToast($"Clip gespeichert: {UiFormat.DurationShort(result.DurationSeconds)} · {UiFormat.FileSize(result.SizeBytes)}", ToastKind.Info, 5);
        }
        Invalidate();
    }

    private void HandleClipFailed(string title, Exception ex)
    {
        Log.Error("Clip-Finalisierung fehlgeschlagen: " + title, ex);
        SetToast($"{title} konnte nicht gespeichert werden: {ex.Message}", ToastKind.Error, 10);
    }

    private void HandleEngineNotice(EngineNotice notice)
    {
        if (notice.Level == EngineNoticeLevel.Warning)
        {
            Log.Warn("Hinweis: " + notice.Message, notice.Exception);
            SetToast(notice.Message, ToastKind.Warning, 8);
        }
        else if (notice.Level == EngineNoticeLevel.Error)
        {
            Log.Error("Fehler: " + notice.Message, notice.Exception);
            SetToast(notice.Message, ToastKind.Error, 9);
        }
        else
        {
            SetToast(notice.Message, ToastKind.Info, 5);
        }
    }

    private void ShowStartError(string title, Exception ex)
    {
        Log.Error(title, ex);
        string detail = ex.Message;
        SetToast(title + ": " + detail, ToastKind.Error, 8);
        MessageBox.Show(this, title + ".\n\n" + detail + "\n\nDetails stehen im Log:\n" + Log.LogFilePath, "ClipStudio",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private bool HasActiveWarningToast()
    {
        return _toastText != null && DateTime.UtcNow < _toastUntilUtc && _toastKind is ToastKind.Warning or ToastKind.Error;
    }

    private void SetToast(string text, ToastKind kind, double seconds)
    {
        _toastText = text;
        _toastKind = kind;
        _toastUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
        _toastWasVisible = true;
        Invalidate();
    }

    private void UpdateStatusPill(string text, Color dotColor, bool pulsing)
    {
        _statusPill.SetState(text, dotColor, pulsing);
        if (_formReady)
        {
            _statusPill.Location = new Point(ClientSize.Width - Theme.S(this, 16) - _statusPill.Width, Theme.S(this, 21));
        }
    }

    private void UpdateFreeSpace()
    {
        _lastFreeSpaceCheckUtc = DateTime.UtcNow;
        string text = string.Empty;
        try
        {
            string full = Path.GetFullPath(_outputDir);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    double gb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                    text = gb >= 10 ? Math.Round(gb).ToString("0", German) + " GB frei" : gb.ToString("0.0", German) + " GB frei";
                }
            }
        }
        catch
        {
            text = string.Empty;
        }

        if (text != _freeSpaceText)
        {
            _freeSpaceText = text;
            Invalidate();
        }
    }

    private void ChooseOutputDirectory()
    {
        if (_isRecording) return;
        using var dlg = new FolderBrowserDialog
        {
            Description = "Speicherort für deine Clips wählen",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(_outputDir) ? _outputDir : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
        };
        if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            _outputDir = dlg.SelectedPath;
            _settingsCard.SetOutputDirectory(_outputDir);
            try { Directory.CreateDirectory(_outputDir); } catch { /* wird beim Start gemeldet */ }
            SyncSettingsFromUi();
            _settings.Save();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
            _recordingCard.Invalidate();
            SetToast("Speicherort geändert: " + _outputDir, ToastKind.Info, 4);
        }
    }

    private void OpenOutputDirectory()
    {
        try
        {
            Directory.CreateDirectory(_outputDir);
            Process.Start(new ProcessStartInfo { FileName = _outputDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Speicherort konnte nicht geöffnet werden", ex);
            SetToast("Speicherort konnte nicht geöffnet werden: " + ex.Message, ToastKind.Warning, 5);
        }
    }

    private void OpenClipFolder(ClipResult clip)
    {
        try
        {
            if (!Directory.Exists(clip.FolderPath))
            {
                SetToast("Clip-Ordner wurde nicht gefunden (evtl. verschoben oder gelöscht).", ToastKind.Warning, 5);
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = clip.FolderPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Clip-Ordner konnte nicht geöffnet werden", ex);
            SetToast("Clip-Ordner konnte nicht geöffnet werden: " + ex.Message, ToastKind.Warning, 5);
        }
    }

    private void PlayClip(ClipResult clip)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(clip.MixWavPath) || !File.Exists(clip.MixWavPath))
            {
                SetToast("Mix-WAV wurde nicht gefunden (evtl. verschoben oder gelöscht).", ToastKind.Warning, 5);
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = clip.MixWavPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Clip konnte nicht abgespielt werden", ex);
            SetToast("Clip konnte nicht abgespielt werden: " + ex.Message, ToastKind.Warning, 5);
        }
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }
        catch (InvalidOperationException) { /* Fenster wird gerade geschlossen */ }
    }

    private void LayoutUi()
    {
        if (ClientSize.Width < 100 || ClientSize.Height < 100) return;
        int pad = Theme.S(this, 16);
        int bodyTop = Theme.S(this, 62);
        int recH = Theme.S(this, 272);
        int leftW = Theme.S(this, 384);
        int bodyBottom = ClientSize.Height - Theme.S(this, 26);
        int rx = pad + leftW + Theme.S(this, 16);
        int rw = Math.Max(Theme.S(this, 300), ClientSize.Width - pad - rx);

        _statusPill.Location = new Point(ClientSize.Width - pad - _statusPill.Width, Theme.S(this, 21));

        int cardsY = bodyTop + Theme.S(this, 22);
        int cardH = Theme.S(this, 98);
        int gap = Theme.S(this, 8);
        for (int i = 0; i < 3; i++)
        {
            _trackCards[i].Bounds = new Rectangle(pad, cardsY + i * (cardH + gap), leftW, cardH);
        }

        int settingsY = cardsY + 3 * cardH + 2 * gap + Theme.S(this, 6);
        _settingsCard.Bounds = new Rectangle(pad, settingsY, leftW, Theme.S(this, 160));

        _recordingCard.Bounds = new Rectangle(rx, bodyTop, rw, recH);

        int clipsLabelY = bodyTop + recH + Theme.S(this, 10);
        int listY = clipsLabelY + Theme.S(this, 22);
        _clipList.Bounds = new Rectangle(rx, listY, rw, Math.Max(Theme.S(this, 80), bodyBottom - listY));
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_formReady) LayoutUi();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Bg);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 16);
        int bodyTop = Theme.S(this, 62);
        int leftW = Theme.S(this, 384);
        int recH = Theme.S(this, 272);

        // Kopfbereich
        var logoRect = new RectangleF(pad, Theme.S(this, 13), Theme.S(this, 34), Theme.S(this, 34));
        Theme.DrawLogo(g, logoRect);
        var titleRect = new Rectangle(pad + Theme.S(this, 46), Theme.S(this, 10), Theme.S(this, 300), Theme.S(this, 26));
        TextRenderer.DrawText(g, "ClipStudio", Theme.FontBig, titleRect, Theme.Text, Theme.LeftCenter);
        var subRect = new Rectangle(pad + Theme.S(this, 46), Theme.S(this, 33), Theme.S(this, 520), Theme.S(this, 17));
        TextRenderer.DrawText(g, "Mikrofon, Discord & PC-Audio – automatisch in Clips", Theme.FontSmall, subRect, Theme.TextMuted, Theme.LeftCenter);

        // Bereichsüberschriften
        var sourcesRect = new Rectangle(pad, bodyTop, leftW, Theme.S(this, 18));
        TextRenderer.DrawText(g, "AUDIOQUELLEN", Theme.FontSection, sourcesRect, Theme.TextMuted, Theme.LeftCenter);

        int rx = pad + leftW + Theme.S(this, 16);
        int rw = Math.Max(Theme.S(this, 300), ClientSize.Width - pad - rx);
        int clipsLabelY = bodyTop + recH + Theme.S(this, 10);
        var clipsRect = new Rectangle(rx, clipsLabelY, Theme.S(this, 200), Theme.S(this, 18));
        TextRenderer.DrawText(g, "LETZTE CLIPS", Theme.FontSection, clipsRect, Theme.TextMuted, Theme.LeftCenter);
        if (_clips.Count > 0)
        {
            string countText = _clips.Count == 1 ? "1 Clip" : $"{_clips.Count} Clips";
            var countRect = new Rectangle(rx + rw / 2, clipsLabelY, rw / 2, Theme.S(this, 18));
            TextRenderer.DrawText(g, countText, Theme.FontSmall, countRect, Theme.TextMuted, Theme.RightCenter);
        }

        DrawFooter(g);
    }

    private void DrawFooter(Graphics g)
    {
        int pad = Theme.S(this, 16);
        var now = DateTime.UtcNow;
        bool toast = _toastText != null && now < _toastUntilUtc;

        string message;
        Color dotColor;
        if (toast)
        {
            message = _toastText!;
            dotColor = _toastKind switch
            {
                ToastKind.Error => Theme.Red,
                ToastKind.Warning => Theme.Amber,
                _ => Theme.Accent
            };
        }
        else if (_isRecording)
        {
            message = "Daueraufnahme läuft – " + (_hotkeyRegistered ? _hotkeyText : "Button") + " speichert die letzten "
                      + RecordingCard.FormatMinSec((long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate) + " Min.";
            dotColor = Theme.Red;
        }
        else
        {
            message = _hotkeyRegistered
                ? "Bereit – " + _hotkeyText + " speichert während der Daueraufnahme die letzten "
                  + RecordingCard.FormatMinSec((long)_settingsCard.SelectedClipSeconds * AudioConst.SampleRate) + " Min."
                : "Bereit.";
            dotColor = Theme.TextDim;
        }

        string right = (_ffmpegAvailable ? "FFmpeg bereit" : "FFmpeg fehlt · WAV-Modus") + (_freeSpaceText.Length > 0 ? "  ·  " + _freeSpaceText : "");
        Color rightColor = _ffmpegAvailable ? Theme.TextDim : Theme.Amber;
        bool lowSpace = false;
        try
        {
            if (_freeSpaceText.Contains("GB", StringComparison.Ordinal) && _freeSpaceText.Length > 0)
            {
                var num = _freeSpaceText.Split(' ')[0];
                if (double.TryParse(num, NumberStyles.Any, German, out double gb) && gb < 2.0) lowSpace = true;
            }
        }
        catch { /* egal */ }
        if (lowSpace) rightColor = Theme.Red;

        int footerHeight = Theme.S(this, 24);
        int footerY = ClientSize.Height - footerHeight;
        var rightSize = TextRenderer.MeasureText(right, Theme.FontSmall, new Size(4000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        var rightRect = new Rectangle(ClientSize.Width - pad - rightSize.Width - Theme.S(this, 4), footerY, rightSize.Width + Theme.S(this, 4), footerHeight);
        TextRenderer.DrawText(g, right, Theme.FontSmall, rightRect, rightColor, Theme.RightCenter);

        float dotSize = Theme.F(this, 5f);
        float dotX = pad + Theme.S(this, 2);
        float dotY = footerY + footerHeight / 2f - dotSize / 2f;
        using (var db = new SolidBrush(dotColor)) g.FillEllipse(db, dotX, dotY, dotSize, dotSize);

        int textLeft = pad + Theme.S(this, 14);
        int textRight = rightRect.Left - Theme.S(this, 16);
        var msgRect = new Rectangle(textLeft, footerY, Math.Max(10, textRight - textLeft), footerHeight);
        TextRenderer.DrawText(g, message, Theme.FontSmall, msgRect, toast ? Theme.Text : Theme.TextMuted, Theme.LeftCenter);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closingAfterStop && (_isRecording || _busyStarting || _busyStopping))
        {
            e.Cancel = true;
            if (_busyStarting || _busyStopping)
            {
                SetToast("Bitte warten, bis der Vorgang abgeschlossen ist.", ToastKind.Info, 3);
                return;
            }

            var result = MessageBox.Show(this,
                "Die Daueraufnahme läuft noch.\n\nAufnahme beenden und ClipStudio schließen?\nNoch nicht mit F9 gespeicherte Minuten gehen verloren.",
                "ClipStudio", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (result == DialogResult.Yes)
            {
                _closingAfterStop = true;
                _ = CloseAfterStopAsync();
            }
            return;
        }

        base.OnFormClosing(e);
        if (!e.Cancel)
        {
            CleanupOnClose();
        }
    }

    private async Task CloseAfterStopAsync()
    {
        try
        {
            await StopRecordingAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Fehler beim Beenden vor dem Schließen", ex);
        }
        _closingAfterStop = true;
        Close();
    }

    private void CleanupOnClose()
    {
        _uiTimer.Stop();
        _monitorTimer.Stop();
        _saveSettingsTimer.Stop();
        UnregisterHotkey();

        if (_trayIcon != null)
        {
            try
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            catch { /* egal */ }
            _trayIcon = null;
        }

        try
        {
            SyncSettingsFromUi();
            _settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warn("Einstellungen konnten beim Beenden nicht gespeichert werden", ex);
        }

        try { _engine.Dispose(); } catch (Exception ex) { Log.Warn("AudioEngine-Dispose-Fehler", ex); }
        try { _appIcon?.Dispose(); } catch { /* egal */ }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

