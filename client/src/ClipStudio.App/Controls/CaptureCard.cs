using System.Drawing.Drawing2D;
using System.Globalization;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

internal enum CaptureUiState
{
    Idle,
    Starting,
    Capturing,
    Stopping
}

/// <summary>Karte für Moduswahl (Aus / Clip-Puffer / Daueraufnahme), Timer, Puffer-Status und F9-Button.</summary>
internal sealed class CaptureCard : RoundedPanel
{
    private static readonly CultureInfo German = CultureInfo.InvariantCulture;

    private readonly FlatButton _modeOff;
    private readonly FlatButton _modeReplay;
    private readonly FlatButton _modeContinuous;
    private readonly FlatButton _startStop;
    private readonly FlatButton _clipButton;
    private readonly WaveformView _waveform;

    private CaptureMode _selectedMode = CaptureMode.Off;
    private CaptureUiState _state = CaptureUiState.Idle;
    private long _recordedFrames;
    private long _bufferedFrames;
    private long _clipLengthFrames = 5 * AudioConst.FramesPerMinute;
    private long _ramBytes;
    private int _pending;
    private int _videoTracks;
    private string? _hotkeyBadge = "F9";

    public event Action<CaptureMode>? ModeSelected;
    public event EventHandler? StartStopClicked;
    public event EventHandler? ClipClicked;

    public WaveformView Waveform => _waveform;

    public string? HotkeyBadge
    {
        get => _hotkeyBadge;
        set { _hotkeyBadge = value; _clipButton.Badge = string.IsNullOrWhiteSpace(value) ? null : value; }
    }

    public CaptureCard()
    {
        FillColor = Theme.Card;
        BorderColor = Theme.Border;
        Radius = 18;

        _modeOff = MakeModeButton("Off", "No buffer, no recording");
        _modeReplay = MakeModeButton("Clip Buffer", "runs in RAM, F9 saves");
        _modeContinuous = MakeModeButton("Continuous", "writes one MKV directly");
        _modeOff.Click += (_, _) => ModeSelected?.Invoke(CaptureMode.Off);
        _modeReplay.Click += (_, _) => ModeSelected?.Invoke(CaptureMode.Replay);
        _modeContinuous.Click += (_, _) => ModeSelected?.Invoke(CaptureMode.Continuous);
        Controls.AddRange([_modeOff, _modeReplay, _modeContinuous]);

        _startStop = new FlatButton
        {
            Style = ButtonStyle.Primary,
            Icon = AppIcon.Record,
            Text = "Select mode",
            Radius = 12,
            IconSize = 16,
            BackColor = Theme.Card,
            Font = Theme.FontButton,
            Enabled = false
        };
        _startStop.Click += (_, _) => StartStopClicked?.Invoke(this, EventArgs.Empty);
        Controls.Add(_startStop);

        _clipButton = new FlatButton
        {
            Style = ButtonStyle.Secondary,
            Icon = AppIcon.Save,
            Text = "Save last 5 min",
            Badge = _hotkeyBadge,
            Radius = 10,
            IconSize = 13,
            BackColor = Theme.Card,
            Font = Theme.FontButtonSmall,
            Enabled = false
        };
        _clipButton.Click += (_, _) => ClipClicked?.Invoke(this, EventArgs.Empty);
        Controls.Add(_clipButton);

        _waveform = new WaveformView { BackColor = Theme.Card };
        Controls.Add(_waveform);
        UpdateClipButtonText();
        ApplyState();
    }

    private static FlatButton MakeModeButton(string text, string hint)
    {
        return new FlatButton
        {
            Text = text,
            Style = ButtonStyle.Dark,
            Radius = 11,
            BackColor = Theme.Card,
            Font = Theme.FontButton,
            Enabled = true
        };
    }

    public void SetClipLength(long frames)
    {
        if (frames <= 0) return;
        _clipLengthFrames = frames;
        UpdateClipButtonText();
        if (_state == CaptureUiState.Idle || _state == CaptureUiState.Starting) Invalidate();
    }

    private void UpdateClipButtonText()
    {
        _clipButton.Text = "Save last " + FormatCompact(_clipLengthFrames);
    }

    public void SetState(CaptureMode selectedMode, CaptureUiState state)
    {
        _selectedMode = selectedMode;
        _state = state;
        if (state == CaptureUiState.Idle)
        {
            _recordedFrames = 0; _bufferedFrames = 0; _ramBytes = 0; _pending = 0;
        }
        ApplyState();
    }

    public void UpdateLive(LiveStatus st)
    {
        if (_state != CaptureUiState.Capturing) return;
        _recordedFrames = st.RecordedFrames;
        _bufferedFrames = st.CurrentClipElapsedFrames;
        _clipLengthFrames = st.CurrentClipLengthFrames;
        _ramBytes = st.RamBytes;
        _pending = st.PendingFinalizations;
        _videoTracks = st.VideoTrackCount;
        Invalidate();
    }

    private void ApplyState()
    {
        bool idle = _state == CaptureUiState.Idle;
        _modeOff.Enabled = idle;
        _modeReplay.Enabled = idle;
        _modeContinuous.Enabled = idle;

        SetModeStyle(_modeOff, _selectedMode == CaptureMode.Off);
        SetModeStyle(_modeReplay, _selectedMode == CaptureMode.Replay);
        SetModeStyle(_modeContinuous, _selectedMode == CaptureMode.Continuous);

        switch (_state)
        {
            case CaptureUiState.Starting:
                _startStop.Enabled = false; _startStop.Style = ButtonStyle.Primary; _startStop.AccentOverride = Theme.Accent;
                _startStop.Icon = AppIcon.Record; _startStop.Text = "Starting recording …";
                _clipButton.Enabled = false;
                break;
            case CaptureUiState.Capturing:
                _startStop.Enabled = true; _startStop.Style = ButtonStyle.Danger; _startStop.AccentOverride = null;
                _startStop.Icon = AppIcon.Stop; _startStop.Text = "Stop recording";
                _clipButton.Enabled = _selectedMode == CaptureMode.Replay;
                break;
            case CaptureUiState.Stopping:
                _startStop.Enabled = false; _startStop.Style = ButtonStyle.Danger; _startStop.AccentOverride = null;
                _startStop.Icon = AppIcon.Stop; _startStop.Text = "Saving …";
                _clipButton.Enabled = false;
                break;
            default:
                _startStop.Enabled = _selectedMode != CaptureMode.Off;
                _startStop.Style = ButtonStyle.Primary; _startStop.AccentOverride = Theme.Accent;
                _startStop.Icon = AppIcon.Record;
                _startStop.Text = _selectedMode switch
                {
                    CaptureMode.Replay => "Start Clip Buffer",
                    CaptureMode.Continuous => "Start Continuous Recording",
                    _ => "Select mode"
                };
                _clipButton.Enabled = false;
                break;
        }
        Invalidate();
    }

    private static void SetModeStyle(FlatButton b, bool active)
    {
        if (active)
        {
            b.Style = ButtonStyle.Primary;
            b.AccentOverride = Theme.Accent;
        }
        else
        {
            b.Style = ButtonStyle.Dark;
            b.AccentOverride = null;
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        // Während des Konstruktors löst Controls.Add bereits Layout aus, bevor alle Buttons existieren.
        if (_modeOff is null || _modeReplay is null || _modeContinuous is null || _startStop is null || _clipButton is null || _waveform is null) return;
        int pad = Theme.S(this, 20);
        int gap = Theme.S(this, 8);
        int w = Width - pad * 2;
        int btnW = (w - gap * 2) / 3;
        int modeY = Theme.S(this, 34);
        int modeH = Theme.S(this, 36);
        _modeOff.Bounds = new Rectangle(pad, modeY, btnW, modeH);
        _modeReplay.Bounds = new Rectangle(pad + btnW + gap, modeY, btnW, modeH);
        _modeContinuous.Bounds = new Rectangle(pad + (btnW + gap) * 2, modeY, w - (btnW + gap) * 2, modeH);

        int actionW = Theme.S(this, 220);
        _startStop.Bounds = new Rectangle(Width - pad - actionW, Theme.S(this, 80), actionW, Theme.S(this, 44));
        _clipButton.Bounds = new Rectangle(Width - pad - actionW, Theme.S(this, 130), actionW, Theme.S(this, 34));

        int waveTop = Theme.S(this, 206);
        _waveform.Bounds = new Rectangle(pad, waveTop, w, Math.Max(Theme.S(this, 40), Height - waveTop - Theme.S(this, 14)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 20);

        var headerRect = new Rectangle(pad, Theme.S(this, 12), Width / 2, Theme.S(this, 17));
        TextRenderer.DrawText(g, "RECORDING MODE", Theme.FontSection, headerRect, Theme.TextMuted, Theme.LeftCenter);

        string modeLabel = _selectedMode switch
        {
            CaptureMode.Replay => "Clip Buffer (RAM)",
            CaptureMode.Continuous => "Continuous (one MKV)",
            _ => "Off"
        };
        var modeRect = new Rectangle(Width / 2 - Theme.S(this, 40), Theme.S(this, 12), Width / 2 - pad + Theme.S(this, 40), Theme.S(this, 17));
        TextRenderer.DrawText(g, modeLabel, Theme.FontSmall, modeRect, _state == CaptureUiState.Capturing ? Theme.Accent : Theme.TextMuted, Theme.RightCenter);

        // Timer
        string timer = FormatHms(_recordedFrames);
        Color timerColor = _state is CaptureUiState.Capturing or CaptureUiState.Stopping ? Theme.Text : Theme.TextDim;
        var timerRect = new Rectangle(pad - Theme.S(this, 2), Theme.S(this, 76), Width - pad * 2 - Theme.S(this, 232), Theme.S(this, 58));
        TextRenderer.DrawText(g, timer, Theme.FontTimer, timerRect, timerColor, Theme.LeftCenter);

        // Status-Text
        int infoY = Theme.S(this, 168);
        int infoH = Theme.S(this, 16);
        string leftText;
        Color leftColor = Theme.TextMuted;
        if (_state == CaptureUiState.Capturing)
        {
            string ram = _ramBytes >= 1024L * 1024 * 1024 ? (_ramBytes / 1073741824.0).ToString("0.00", German) + " GB" : (_ramBytes / 1048576.0).ToString("0", German) + " MB";
            if (_selectedMode == CaptureMode.Continuous)
            {
                leftText = $"Continuous recording running · RAM {ram}" + (_videoTracks > 0 ? $" · {_videoTracks} video track(s)" : " · audio only");
            }
            else
            {
                leftText = $"Buffer {FormatMinSec(_bufferedFrames)} / {FormatMinSec(_clipLengthFrames)} · RAM {ram}" + (_videoTracks > 0 ? $" · {_videoTracks} video" : " · audio");
            }
            leftColor = Theme.Text;
        }
        else if (_state == CaptureUiState.Starting) { leftText = "Preparing recording (encoder/sources) …"; leftColor = Theme.Amber; }
        else if (_state == CaptureUiState.Stopping) { leftText = _pending > 0 ? "Saving clips …" : "Stopping recording …"; leftColor = Theme.Amber; }
        else
        {
            leftText = _selectedMode == CaptureMode.Off
                ? "Default: Off – select Clip Buffer or Continuous."
                : (_selectedMode == CaptureMode.Replay
                    ? $"Ready – {FormatMinSec(_clipLengthFrames)} buffer in RAM, F9 saves."
                    : "Ready – continuous recording writes one MKV per session.");
        }
        var leftRect = new Rectangle(pad, infoY, Width / 2 + Theme.S(this, 60), infoH);
        TextRenderer.DrawText(g, leftText, Theme.FontSmall, leftRect, leftColor, Theme.LeftCenter);

        if (_state == CaptureUiState.Capturing && _selectedMode == CaptureMode.Replay)
        {
            string rightText = _pending > 0 ? "Clip is being saved in the background …" : (_bufferedFrames >= _clipLengthFrames ? "Buffer full – F9 saves the last " + FormatMinSec(_clipLengthFrames) + " min" : "Buffer is filling …");
            Color rc = _pending > 0 ? Theme.Amber : Theme.TextMuted;
            var rightRect = new Rectangle(Width / 2 + Theme.S(this, 20), infoY, Width / 2 - pad - Theme.S(this, 20), infoH);
            TextRenderer.DrawText(g, rightText, Theme.FontSmall, rightRect, rc, Theme.RightCenter);
        }

        // Fortschrittsbalken
        int barY = Theme.S(this, 190);
        int barH = Math.Max(4, Theme.S(this, 6));
        var barRect = new RectangleF(pad, barY, Width - pad * 2, barH);
        Theme.FillRound(g, Theme.Input, barRect, barH / 2f);
        float progress = 0f;
        Color fill = Theme.Accent;
        if (_state == CaptureUiState.Capturing)
        {
            if (_selectedMode == CaptureMode.Continuous) { progress = 1f; fill = Theme.Red; }
            else
            {
                progress = _clipLengthFrames > 0 ? Math.Clamp((float)_bufferedFrames / _clipLengthFrames, 0f, 1f) : 0f;
                fill = _pending > 0 ? Theme.Amber : Theme.Accent;
            }
        }
        else if (_state == CaptureUiState.Stopping) { progress = 1f; fill = Theme.Amber; }
        if (progress > 0.001f)
        {
            var state = g.Save();
            using (var clipPath = Theme.RoundRect(barRect, barH / 2f))
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                float fw = Math.Max(barH, (Width - pad * 2) * progress);
                using var grad = new LinearGradientBrush(new RectangleF(pad, barY, Math.Max(2, Width - pad * 2), barH), fill, Theme.Blend(fill, Color.White, 0.25f), 0f);
                g.FillRectangle(grad, new RectangleF(pad, barY, fw, barH));
            }
            g.Restore(state);
        }
    }

    internal static string FormatHms(long frames)
    {
        long total = Math.Max(0, frames) / AudioConst.SampleRate;
        return $"{total / 3600:00}:{total / 60 % 60:00}:{total % 60:00}";
    }

    internal static string FormatMinSec(long frames)
    {
        long total = Math.Max(0, frames) / AudioConst.SampleRate;
        long h = total / 3600, m = total / 60 % 60, s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    internal static string FormatCompact(long frames)
    {
        double seconds = Math.Max(0, frames) / (double)AudioConst.SampleRate;
        if (seconds < 60) return $"{(int)Math.Round(seconds, MidpointRounding.AwayFromZero)} sec";
        double minutes = seconds / 60.0;
        if (Math.Abs(minutes - Math.Round(minutes)) < 0.02)
        {
            int m = (int)Math.Round(minutes);
            if (m >= 120 && m % 60 == 0) return $"{m / 60} h";
            return $"{m} min";
        }
        return minutes.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " min";
    }
}
