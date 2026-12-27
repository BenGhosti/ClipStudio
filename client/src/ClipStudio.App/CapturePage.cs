using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Aufnahme-Seite: Audio-/Videoquellen, Moduswahl (Aus/Puffer/Daueraufnahme), Qualität und F9.</summary>
internal sealed class CapturePage : Panel
{
    private readonly MainForm _host;
    private readonly TrackCard[] _audioCards = new TrackCard[AudioConst.SourceTrackCount];
    private readonly VideoSourceCard _videoCard;
    private readonly CaptureCard _captureCard;
    private readonly QualityCard _qualityCard;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private readonly List<DeviceInfo> _micDevices;

    private CaptureMode _selectedMode = CaptureMode.Off;
    private CaptureUiState _uiState = CaptureUiState.Idle;
    private bool _isCapturing;
    private bool _busyStarting;
    private bool _busyStopping;
    private bool _loading = true;
    private int _encoderInfoVersion;

    public CapturePage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _micDevices = AudioEngine.GetCaptureDevices();

        _audioCards[(int)TrackKind.Mic] = new TrackCard(TrackKind.Mic);
        _audioCards[(int)TrackKind.Discord] = new TrackCard(TrackKind.Discord);
        _audioCards[(int)TrackKind.Spotify] = new TrackCard(TrackKind.Spotify);
        _audioCards[(int)TrackKind.Pc] = new TrackCard(TrackKind.Pc);
        foreach (var c in _audioCards) { c.Height = Theme.S(this, 94); Controls.Add(c); }

        _videoCard = new VideoSourceCard();
        Controls.Add(_videoCard);

        _captureCard = new CaptureCard();
        Controls.Add(_captureCard);

        _qualityCard = new QualityCard();
        Controls.Add(_qualityCard);

        WireAudioCard(_audioCards[(int)TrackKind.Mic]);
        WireAudioCard(_audioCards[(int)TrackKind.Discord]);
        WireAudioCard(_audioCards[(int)TrackKind.Spotify]);
        WireAudioCard(_audioCards[(int)TrackKind.Pc]);

        _videoCard.Changed += (_, _) =>
        {
            if (_loading) return;
            ApplySettingsFromUi();
            _qualityCard.RefreshFor(_host.Settings.Video, _videoCard.GetSelectedMonitors(), _videoCard.VideoEnabled);
            UpdateEncoderInfoAsync();
        };
        _qualityCard.Changed += (_, _) =>
        {
            if (_loading) return;
            ApplySettingsFromUi();
            _qualityCard.RefreshFor(_host.Settings.Video, _videoCard.GetSelectedMonitors(), _videoCard.VideoEnabled);
            UpdateEncoderInfoAsync();
        };

        _captureCard.ModeSelected += OnModeSelected;
        _captureCard.StartStopClicked += async (_, _) => await ToggleCaptureAsync();
        _captureCard.ClipClicked += (_, _) => TriggerClip();

        LoadSettingsToUi();

        _timer.Tick += OnTick;
        _timer.Start();
    }

    public bool IsCapturing => _isCapturing;
    public bool IsBusy => _busyStarting || _busyStopping;

    public void UpdateHotkeyBadge()
    {
        _captureCard.HotkeyBadge = _host.HotkeyDisplay;
    }

    public void RefreshEncoderInfo() => UpdateEncoderInfoAsync();

    public async Task StopForCloseAsync()
    {
        if (_isCapturing && !_busyStopping) await StopCaptureAsync();
    }

    private void WireAudioCard(TrackCard card)
    {
        card.EnabledChangedByUser += (_, _) =>
        {
            if (_loading) return;
            ApplyGains();
            ApplySettingsFromUi();
        };
        card.GainChanged += (_, _) =>
        {
            if (_loading) return;
            ApplyGains();
            ApplySettingsFromUi();
        };
        if (card.HasDeviceDropdown)
        {
            card.DeviceChanged += (_, _) =>
            {
                if (_loading) return;
                ApplySettingsFromUi();
            };
        }
    }

    public void LoadSettingsToUi()
    {
        _loading = true;
        var s = _host.Settings;
        var mic = _audioCards[(int)TrackKind.Mic];
        var discord = _audioCards[(int)TrackKind.Discord];
        var spotify = _audioCards[(int)TrackKind.Spotify];
        var pc = _audioCards[(int)TrackKind.Pc];

        var labels = new List<string>();
        int selected = 0;
        for (int i = 0; i < _micDevices.Count; i++)
        {
            var d = _micDevices[i];
            labels.Add(d.IsDefault ? d.Name + "  ·  Default" : d.Name);
            if (!string.IsNullOrWhiteSpace(s.MicDeviceId) && string.Equals(d.Id, s.MicDeviceId, StringComparison.OrdinalIgnoreCase)) selected = i;
            else if (string.IsNullOrWhiteSpace(s.MicDeviceId) && d.IsDefault) selected = i;
        }
        if (!string.IsNullOrWhiteSpace(s.MicDeviceId) && _micDevices.Count > 0 && !string.Equals(_micDevices[selected].Id, s.MicDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            int def = _micDevices.FindIndex(d => d.IsDefault);
            selected = def >= 0 ? def : 0;
        }
        mic.SetDevices(labels, _micDevices.Count > 0 ? selected : 0);
        mic.InitializeState(s.MicEnabled && _micDevices.Count > 0, s.MicGain);
        discord.SetInfo("Searching …", Theme.TextMuted, false);
        discord.InitializeState(s.DiscordEnabled, s.DiscordGain);
        spotify.SetInfo("Searching …", Theme.TextMuted, false);
        spotify.InitializeState(s.SpotifyEnabled, s.SpotifyGain);
        pc.SetInfo("All other apps & system sounds (without Discord/Spotify)", Theme.TextMuted, false);
        pc.InitializeState(s.PcEnabled, s.PcGain);

        // Video/Monitore: gespeicherte Indizes auf vorhandene Monitore filtern
        var v = s.Video.Clone();
        var avail = _host.Monitors.Select(m => m.Index).ToHashSet();
        v.MonitorIndices = v.MonitorIndices.Where(i => avail.Contains(i)).ToList();
        s.Video.MonitorIndices = [.. v.MonitorIndices];
        _videoCard.SetMonitors(_host.Monitors, v);
        _videoCard.ApplyTo(s.Video);
        _qualityCard.LoadFrom(s.Video, s.ClipLengthSeconds, _videoCard.GetSelectedMonitors());
        _captureCard.SetClipLength((long)s.ClipLengthSeconds * AudioConst.SampleRate);
        _captureCard.HotkeyBadge = _host.HotkeyDisplay;
        _selectedMode = CaptureMode.Off;
        _uiState = CaptureUiState.Idle;
        _isCapturing = false;
        _captureCard.SetState(_selectedMode, _uiState);
        ApplyGains();
        _loading = false;
        _qualityCard.RefreshFor(s.Video, _videoCard.GetSelectedMonitors(), _videoCard.VideoEnabled);
        UpdateEncoderInfoAsync();
    }

    private async void UpdateEncoderInfoAsync()
    {
        int ver = ++_encoderInfoVersion;
        string ff = _host.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ff) || !File.Exists(ff))
        {
            _qualityCard.SetEncoderInfo("FFmpeg missing – video unavailable", true);
            return;
        }
        var codec = _host.Settings.Video.Codec;
        var mode = _host.Settings.Video.EncoderMode;
        _qualityCard.SetEncoderInfo("Encoder: checking …", false);
        try
        {
            var choice = await Task.Run(() => EncoderDetector.Resolve(ff, codec, mode));
            if (ver != _encoderInfoVersion || IsDisposed) return;
            _qualityCard.SetEncoderInfo($"Encoder: {choice.DisplayName} ({(choice.Hardware ? "Hardware" : "Software")})", false);
        }
        catch (Exception ex)
        {
            if (ver != _encoderInfoVersion || IsDisposed) return;
            _qualityCard.SetEncoderInfo("Encoder: " + ex.Message, true);
        }
    }

    public void UpdateDiscordInfo(DiscordProcessInfo? info, bool switching = false)
    {
        var card = _audioCards[(int)TrackKind.Discord];
        if (switching) card.SetInfo("Connecting to Discord …", Theme.Amber, true, Theme.Amber);
        else if (info != null) card.SetInfo($"Detected · {info.DisplayName}.exe · PID {info.Pid}", Theme.TextMuted, true, Theme.Green);
        else card.SetInfo("Not running – track stays silent", Theme.Amber, true, Theme.Amber);
    }

    public void UpdateSpotifyInfo(DiscordProcessInfo? info, bool switching = false)
    {
        var card = _audioCards[(int)TrackKind.Spotify];
        if (switching) card.SetInfo("Connecting to Spotify …", Theme.Amber, true, Theme.Amber);
        else if (info != null) card.SetInfo($"Detected · {info.DisplayName}.exe · PID {info.Pid}", Theme.TextMuted, true, Theme.Green);
        else card.SetInfo("Not running – track stays silent", Theme.Amber, true, Theme.Amber);
    }

    private void ApplyGains()
    {
        var mic = _audioCards[(int)TrackKind.Mic];
        var discord = _audioCards[(int)TrackKind.Discord];
        var spotify = _audioCards[(int)TrackKind.Spotify];
        var pc = _audioCards[(int)TrackKind.Pc];
        _host.Engine.SetGains(
            mic.IsTrackEnabled ? mic.GainPercent / 100f : 0f,
            discord.IsTrackEnabled ? discord.GainPercent / 100f : 0f,
            spotify.IsTrackEnabled ? spotify.GainPercent / 100f : 0f,
            pc.IsTrackEnabled ? pc.GainPercent / 100f : 0f);
    }

    private void ApplySettingsFromUi()
    {
        if (_loading) return;
        var s = _host.Settings;
        var mic = _audioCards[(int)TrackKind.Mic];
        var discord = _audioCards[(int)TrackKind.Discord];
        var spotify = _audioCards[(int)TrackKind.Spotify];
        var pc = _audioCards[(int)TrackKind.Pc];
        s.MicEnabled = mic.IsTrackEnabled;
        s.DiscordEnabled = discord.IsTrackEnabled;
        s.SpotifyEnabled = spotify.IsTrackEnabled;
        s.PcEnabled = pc.IsTrackEnabled;
        s.MicGain = mic.GainPercent;
        s.DiscordGain = discord.GainPercent;
        s.SpotifyGain = spotify.GainPercent;
        s.PcGain = pc.GainPercent;
        int mi = mic.SelectedDeviceIndex;
        if (_micDevices.Count > 0 && mi >= 0 && mi < _micDevices.Count) s.MicDeviceId = _micDevices[mi].Id;
        _videoCard.ApplyTo(s.Video);
        _qualityCard.ApplyTo(s.Video);
        s.ClipLengthSeconds = _qualityCard.SelectedClipSeconds;
        s.Video.ClipLengthSeconds = s.ClipLengthSeconds;
        _captureCard.SetClipLength((long)s.ClipLengthSeconds * AudioConst.SampleRate);
        _host.MarkSettingsDirty();
    }

    private void LockControls(bool locked)
    {
        foreach (var c in _audioCards) c.SetRecordingLocked(locked);
        _videoCard.SetLocked(locked);
        _qualityCard.SetLocked(locked);
    }

    private void OnModeSelected(CaptureMode mode)
    {
        if (_isCapturing || _busyStarting || _busyStopping) return;
        _selectedMode = mode;
        _uiState = CaptureUiState.Idle;
        _captureCard.SetState(_selectedMode, _uiState);
        _host.SetStatus("Ready", Theme.TextMuted, false);
        if (mode == CaptureMode.Replay)
            _host.SetToast(_host.Settings.ClipLengthSeconds > 0 ? $"Clip Buffer selected – click “Start Clip Buffer”. F9 saves the last {CaptureCard.FormatMinSec((long)_host.Settings.ClipLengthSeconds * AudioConst.SampleRate)} min." : "Clip Buffer selected.", ToastKind.Info, 4);
        else if (mode == CaptureMode.Continuous)
            _host.SetToast("Continuous Recording selected – click “Start Continuous Recording”. One MKV is created per session.", ToastKind.Info, 4);
    }

    private async Task ToggleCaptureAsync()
    {
        if (_busyStarting || _busyStopping) return;
        if (_isCapturing) await StopCaptureAsync();
        else await StartCaptureAsync();
    }

    private async Task StartCaptureAsync()
    {
        if (_isCapturing || _busyStarting || _busyStopping) return;
        if (_selectedMode == CaptureMode.Off)
        {
            _host.SetToast("First select “Clip Buffer” or “Continuous Recording”.", ToastKind.Warning, 3.5);
            return;
        }
        ApplySettingsFromUi();
        var s = _host.Settings;
        var mic = _audioCards[(int)TrackKind.Mic];
        var discord = _audioCards[(int)TrackKind.Discord];
        var spotify = _audioCards[(int)TrackKind.Spotify];
        var pc = _audioCards[(int)TrackKind.Pc];
        bool videoOn = _videoCard.VideoEnabled;
        var selectedMonitors = _videoCard.GetSelectedMonitors();

        if (!mic.IsTrackEnabled && !discord.IsTrackEnabled && !spotify.IsTrackEnabled && !pc.IsTrackEnabled && !videoOn)
        {
            _host.SetToast("Please enable at least one audio or video source.", ToastKind.Warning, 4);
            return;
        }
        if (mic.IsTrackEnabled && _micDevices.Count == 0)
        {
            _host.SetToast("No microphone found – disable the microphone or connect a device.", ToastKind.Warning, 5);
            return;
        }
        if (videoOn && selectedMonitors.Count == 0)
        {
            _host.SetToast("Video is enabled, but no monitor is selected.", ToastKind.Warning, 4);
            return;
        }
        if (videoOn && (string.IsNullOrWhiteSpace(_host.FfmpegPath) || !File.Exists(_host.FfmpegPath)))
        {
            _host.SetToast("FFmpeg was not found – video is unavailable (audio still works).", ToastKind.Error, 6);
            return;
        }

        int micIdx = mic.SelectedDeviceIndex;
        string? micId = micIdx >= 0 && micIdx < _micDevices.Count ? _micDevices[micIdx].Id : null;
        long clipFrames = (long)s.ClipLengthSeconds * AudioConst.SampleRate;
        var cap = new CaptureOptions
        {
            MicEnabled = mic.IsTrackEnabled,
            DiscordEnabled = discord.IsTrackEnabled,
            SpotifyEnabled = spotify.IsTrackEnabled,
            PcEnabled = pc.IsTrackEnabled,
            MicNoiseGate = _host.Settings.MicNoiseGateEnabled,
            MicNoiseGateThresholdDb = _host.Settings.MicNoiseGateThresholdDb,
            MicDeviceId = micId,
            ClipLengthFrames = clipFrames
        };
        var outOpt = new OutputOptions
        {
            OutputDirectory = _host.Library.ClipsDir,
            FfmpegPath = _host.FfmpegPath,
            FfprobePath = _host.FfprobePath,
            AudioCodec = s.Video.AudioCodec,
            AudioBitrateKbps = s.Video.AudioBitrateKbps
        };
        var vset = s.Video.Clone();
        vset.Enabled = videoOn;
        vset.MonitorIndices = selectedMonitors.Select(m => m.Index).ToList();
        vset.ClipLengthSeconds = s.ClipLengthSeconds;

        _busyStarting = true;
        _uiState = CaptureUiState.Starting;
        _captureCard.SetState(_selectedMode, _uiState);
        LockControls(true);
        _host.SetStatus("Starting …", Theme.Amber, true);
        try
        {
            ApplyGains();
            await _host.Engine.StartAsync(cap, outOpt, vset, _selectedMode);
            _busyStarting = false;
            _isCapturing = true;
            _uiState = CaptureUiState.Capturing;
            _captureCard.SetState(_selectedMode, _uiState);
            _captureCard.Waveform.BeginRecording();
            _host.OnCaptureStateChanged(true);
            string len = CaptureCard.FormatMinSec(clipFrames);
            if (_selectedMode == CaptureMode.Replay)
            {
                _host.SetStatus("Clip buffer active", Theme.Accent, true);
                _host.SetToast($"Clip buffer running – F9 saves the last {len} min{(videoOn ? " incl. video" : " (audio only)")}.", ToastKind.Info, 4);
            }
            else
            {
                _host.SetStatus("Continuous recording running", Theme.Red, true);
                _host.SetToast("Continuous recording running – a master MKV is saved when you stop.", ToastKind.Info, 4);
            }
        }
        catch (Exception ex)
        {
            _busyStarting = false;
            _isCapturing = false;
            _uiState = CaptureUiState.Idle;
            _captureCard.SetState(_selectedMode, _uiState);
            LockControls(false);
            _host.SetStatus("Ready", Theme.TextMuted, false);
            _host.ShowStartError("Recording could not be started", ex);
        }
    }

    private async Task StopCaptureAsync()
    {
        if (!_isCapturing || _busyStopping) return;
        _busyStopping = true;
        _uiState = CaptureUiState.Stopping;
        _captureCard.SetState(_selectedMode, _uiState);
        _captureCard.Waveform.EndRecording();
        _host.SetStatus("Saving …", Theme.Amber, true);
        bool error = false;
        try
        {
            await _host.Engine.StopAsync();
        }
        catch (Exception ex)
        {
            error = true;
            Log.Error("Error while stopping the recording", ex);
            _host.SetToast("Error while stopping the recording: " + ex.Message, ToastKind.Error, 8);
        }
        finally
        {
            _busyStopping = false;
            _isCapturing = false;
            _uiState = CaptureUiState.Idle;
            _captureCard.SetState(_selectedMode, _uiState);
            _captureCard.Waveform.EndRecording();
            LockControls(false);
            ApplyGains();
            _host.SetStatus("Ready", Theme.TextMuted, false);
            _host.OnCaptureStateChanged(false);
            if (!error)
            {
                _host.SetToast(_selectedMode == CaptureMode.Continuous ? "Continuous recording stopped – the clip was added to the library." : "Clip buffer stopped.", ToastKind.Info, 4);
            }
        }
    }

    /// <summary>F9 / „Letzte X Min speichern“ – nur im laufenden Clip-Puffer.</summary>
    public bool TriggerClip()
    {
        if (_selectedMode == CaptureMode.Off || !_isCapturing)
        {
            _host.SetToast("F9: Clip Buffer is not running – select Clip Buffer and press Start first.", ToastKind.Warning, 3.5);
            return false;
        }
        if (_selectedMode == CaptureMode.Continuous)
        {
            _host.SetToast("F9 is disabled during Continuous Recording – stop recording to save the clip.", ToastKind.Warning, 3.5);
            return false;
        }
        if (_busyStopping || _uiState != CaptureUiState.Capturing) return false;
        ApplyGains();
        bool ok = _host.Engine.SaveReplayClipNow();
        if (ok)
        {
            _host.OnClipTriggered();
            _captureCard.Invalidate();
            return true;
        }
        _host.SetToast("Buffer not ready yet (or video is still starting) – try again in a moment.", ToastKind.Warning, 2.5);
        return false;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        // While another tab is open and nothing is recording there is nothing to animate or consume.
        if (!Visible && !_isCapturing) return;
        var meters = _host.Engine.ConsumeMeters();
        bool showMeters = _isCapturing && _uiState == CaptureUiState.Capturing;
        for (int t = 0; t < _audioCards.Length; t++)
        {
            _audioCards[t].SetMeterVisible(showMeters);
            _audioCards[t].SetMeter(showMeters ? meters.MeterPeak[t] : 0f);
        }
        if (showMeters)
        {
            _captureCard.Waveform.AddColumn(meters.WavePeak[0], meters.WavePeak[1], meters.WavePeak[2], meters.WavePeak[3]);
            var live = _host.Engine.GetLiveStatus();
            if (live.IsRunning) _captureCard.UpdateLive(live);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED – flicker-free child controls
            return cp;
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // Während des Konstruktors löst Controls.Add bereits Layout aus, bevor alle Karten existieren.
        if (_videoCard is null || _captureCard is null || _qualityCard is null) return;
        int pad = Theme.S(this, 16);
        int top = Theme.S(this, 2);
        int leftW = Theme.S(this, 384);
        int gap = Theme.S(this, 14);
        int cardH = Theme.S(this, 94), cardGap = Theme.S(this, 5);
        for (int i = 0; i < _audioCards.Length; i++)
        {
            _audioCards[i].Bounds = new Rectangle(pad, top + i * (cardH + cardGap), leftW, cardH);
        }
        int videoY = top + _audioCards.Length * cardH + (_audioCards.Length - 1) * cardGap + Theme.S(this, 6);
        int bottom = Height - Theme.S(this, 4);
        _videoCard.Bounds = new Rectangle(pad, videoY, leftW, Math.Max(Theme.S(this, 128), bottom - videoY));

        int rx = pad + leftW + gap;
        int rw = Math.Max(Theme.S(this, 420), Width - pad - rx);
        int capH = Theme.S(this, 300);
        _captureCard.Bounds = new Rectangle(rx, top, rw, capH);
        _qualityCard.Bounds = new Rectangle(rx, top + capH + Theme.S(this, 8), rw, Math.Max(Theme.S(this, 200), bottom - (top + capH + Theme.S(this, 8))));
    }
}
