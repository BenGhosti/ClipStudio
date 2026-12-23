using System.Drawing.Drawing2D;
using System.Globalization;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

internal enum RecordingUiState
{
    Idle,
    Starting,
    Recording,
    Stopping
}

internal sealed class RecordingCard : RoundedPanel
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly FlatButton _actionButton;
    private readonly FlatButton _splitButton;
    private readonly WaveformView _waveform;

    private RecordingUiState _state = RecordingUiState.Idle;
    private long _recordedFrames;
    private long _bufferedFrames;
    private long _clipLengthFrames = 5 * AudioConst.FramesPerMinute;
    private int _pendingFinalizations;
    private string? _hotkeyBadge = "F9";

    public event EventHandler? StartStopClicked;
    public event EventHandler? SplitClicked;

    public string? HotkeyBadge
    {
        get => _hotkeyBadge;
        set
        {
            _hotkeyBadge = value;
            _splitButton.Badge = string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    public RecordingCard()
    {
        FillColor = Theme.Card;
        BorderColor = Theme.Border;
        Radius = 18;

        _actionButton = new FlatButton
        {
            Style = ButtonStyle.Primary,
            Icon = AppIcon.Record,
            Text = "Aufnahme starten",
            Radius = 13,
            IconSize = 17,
            BackColor = Theme.Card,
            Font = Theme.FontButton
        };
        _actionButton.Click += (_, _) => StartStopClicked?.Invoke(this, EventArgs.Empty);
        Controls.Add(_actionButton);

        _splitButton = new FlatButton
        {
            Style = ButtonStyle.Secondary,
            Icon = AppIcon.Save,
            Text = "Letzte 5 Min speichern",
            Badge = _hotkeyBadge,
            Radius = 11,
            IconSize = 14,
            BackColor = Theme.Card,
            Font = Theme.FontButtonSmall,
            Enabled = false
        };
        _splitButton.Click += (_, _) => SplitClicked?.Invoke(this, EventArgs.Empty);
        Controls.Add(_splitButton);

        _waveform = new WaveformView { BackColor = Theme.Card };
        Controls.Add(_waveform);
        UpdateReplayButtonText();
    }

    public void SetClipLength(long frames)
    {
        if (frames <= 0) return;
        _clipLengthFrames = frames;
        UpdateReplayButtonText();
        if (_state == RecordingUiState.Idle) Invalidate();
    }

    private void UpdateReplayButtonText()
    {
        _splitButton.Text = "Letzte " + FormatCompact(_clipLengthFrames) + " speichern";
    }

    public void SetIdleState()
    {
        _state = RecordingUiState.Idle;
        _recordedFrames = 0;
        _bufferedFrames = 0;
        _pendingFinalizations = 0;

        _actionButton.Enabled = true;
        _actionButton.Style = ButtonStyle.Primary;
        _actionButton.AccentOverride = null;
        _actionButton.Icon = AppIcon.Record;
        _actionButton.Text = "Aufnahme starten";
        _splitButton.Enabled = false;
        _waveform.EndRecording();
        Invalidate();
    }

    public void SetStartingState()
    {
        _state = RecordingUiState.Starting;
        _actionButton.Enabled = false;
        _actionButton.Style = ButtonStyle.Primary;
        _actionButton.AccentOverride = null;
        _actionButton.Icon = AppIcon.Record;
        _actionButton.Text = "Starte Aufnahme …";
        _splitButton.Enabled = false;
        Invalidate();
    }

    public void SetRecordingState()
    {
        _state = RecordingUiState.Recording;
        _recordedFrames = 0;
        _bufferedFrames = 0;
        _pendingFinalizations = 0;

        _actionButton.Enabled = true;
        _actionButton.Style = ButtonStyle.Danger;
        _actionButton.AccentOverride = null;
        _actionButton.Icon = AppIcon.Stop;
        _actionButton.Text = "Aufnahme beenden";
        _splitButton.Enabled = true;
        _waveform.BeginRecording();
        Invalidate();
    }

    public void SetStoppingState()
    {
        _state = RecordingUiState.Stopping;
        _actionButton.Enabled = false;
        _actionButton.Style = ButtonStyle.Danger;
        _actionButton.Icon = AppIcon.Stop;
        _actionButton.Text = "Beende Aufnahme …";
        _splitButton.Enabled = false;
        _waveform.EndRecording();
        Invalidate();
    }

    public void UpdateStatus(LiveStatus status)
    {
        if (_state != RecordingUiState.Recording) return;
        _recordedFrames = status.RecordedFrames;
        _bufferedFrames = status.CurrentClipElapsedFrames;
        _clipLengthFrames = status.CurrentClipLengthFrames;
        _pendingFinalizations = status.PendingFinalizations;
        Invalidate();
    }

    public void AddWavePeaks(float mic, float discord, float pc)
    {
        if (_state == RecordingUiState.Recording)
        {
            _waveform.AddColumn(mic, discord, pc);
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_actionButton is null || _splitButton is null || _waveform is null) return;
        int pad = Theme.S(this, 20);
        int btnW = Theme.S(this, 205);
        int btnX = Width - pad - btnW;
        _actionButton.Bounds = new Rectangle(btnX, Theme.S(this, 30), btnW, Theme.S(this, 46));
        _splitButton.Bounds = new Rectangle(btnX, Theme.S(this, 82), btnW, Theme.S(this, 34));

        int waveTop = Theme.S(this, 155);
        int waveH = Math.Max(Theme.S(this, 40), Height - waveTop - Theme.S(this, 14));
        _waveform.Bounds = new Rectangle(pad, waveTop, Math.Max(50, Width - pad * 2), waveH);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 20);

        // Kopfzeile
        var headerRect = new Rectangle(pad, Theme.S(this, 12), Width / 2, Theme.S(this, 17));
        TextRenderer.DrawText(g, "DAUERAUFNAHME", Theme.FontSection, headerRect, Theme.TextMuted, Theme.LeftCenter);

        string rightHeader = _state switch
        {
            RecordingUiState.Recording => $"Rollpuffer: {FormatMinSec(_clipLengthFrames)} Min",
            RecordingUiState.Stopping => _pendingFinalizations > 0 ? "Clips werden gespeichert" : "Aufnahme wird beendet",
            RecordingUiState.Starting => "Rollpuffer wird vorbereitet",
            _ => $"Rollpuffer: {FormatMinSec(_clipLengthFrames)} Min"
        };
        var rightHeaderRect = new Rectangle(Width / 2 - Theme.S(this, 80), Theme.S(this, 12), Width / 2 - pad + Theme.S(this, 80), Theme.S(this, 17));
        TextRenderer.DrawText(g, rightHeader, Theme.FontSmall, rightHeaderRect, Theme.TextMuted, Theme.RightCenter);

        // Timer (Gesamtzeit der Daueraufnahme)
        string timer = FormatHms(_recordedFrames);
        Color timerColor = _state is RecordingUiState.Recording or RecordingUiState.Stopping ? Theme.Text : Theme.TextDim;
        var timerRect = new Rectangle(pad - Theme.S(this, 2), Theme.S(this, 25), Width - pad * 2 - Theme.S(this, 220), Theme.S(this, 61));
        TextRenderer.DrawText(g, timer, Theme.FontTimer, timerRect, timerColor, Theme.LeftCenter);

        // Fortschritts-Texte
        int labelY = Theme.S(this, 121);
        int labelH = Theme.S(this, 16);
        string leftLabel;
        Color leftColor = Theme.TextMuted;
        switch (_state)
        {
            case RecordingUiState.Recording:
                leftLabel = $"Daueraufnahme · Puffer {FormatMinSec(_bufferedFrames)} / {FormatMinSec(_clipLengthFrames)}";
                leftColor = Theme.Text;
                break;
            case RecordingUiState.Starting:
                leftLabel = "Daueraufnahme wird vorbereitet …";
                leftColor = Theme.Amber;
                break;
            case RecordingUiState.Stopping:
                leftLabel = _pendingFinalizations > 0 ? "Clips werden gespeichert …" : "Aufnahme wird beendet …";
                leftColor = Theme.Amber;
                break;
            default:
                leftLabel = $"Bereit – F9 speichert die letzten {FormatMinSec(_clipLengthFrames)} Min";
                break;
        }
        var leftLabelRect = new Rectangle(pad, labelY, Width / 2 + Theme.S(this, 60), labelH);
        TextRenderer.DrawText(g, leftLabel, Theme.FontSmall, leftLabelRect, leftColor, Theme.LeftCenter);

        if (_state == RecordingUiState.Recording)
        {
            string rightLabel;
            Color rightColor;
            if (_pendingFinalizations > 0)
            {
                rightLabel = "Clip wird im Hintergrund gespeichert …";
                rightColor = Theme.Amber;
            }
            else
            {
                rightLabel = $"F9 speichert die letzten {FormatMinSec(_clipLengthFrames)} Min";
                rightColor = Theme.TextMuted;
            }
            var rightLabelRect = new Rectangle(Width / 2 - Theme.S(this, 10), labelY, Width / 2 - pad + Theme.S(this, 10), labelH);
            TextRenderer.DrawText(g, rightLabel, Theme.FontSmall, rightLabelRect, rightColor, Theme.RightCenter);
        }

        // Fortschrittsbalken = Füllstand des Rollpuffers
        int barY = Theme.S(this, 141);
        int barH = Math.Max(4, Theme.S(this, 6));
        var barRect = new RectangleF(pad, barY, Width - pad * 2, barH);
        Theme.FillRound(g, Theme.Input, barRect, barH / 2f);

        float progress = 0f;
        if (_state == RecordingUiState.Recording && _clipLengthFrames > 0)
        {
            progress = Math.Clamp((float)_bufferedFrames / _clipLengthFrames, 0f, 1f);
        }
        else if (_state == RecordingUiState.Stopping)
        {
            progress = 1f;
        }

        if (progress > 0.001f)
        {
            var state = g.Save();
            using (var clipPath = Theme.RoundRect(barRect, barH / 2f))
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                float fillW = Math.Max(barH, (Width - pad * 2) * progress);
                bool savingOrStopping = _pendingFinalizations > 0 || _state == RecordingUiState.Stopping;
                Color fillColor = savingOrStopping ? Theme.Amber : Theme.Accent;
                using var grad = new LinearGradientBrush(new RectangleF(pad, barY, Math.Max(2, Width - pad * 2), barH), fillColor, Theme.Blend(fillColor, Color.White, 0.25f), 0f);
                g.FillRectangle(grad, new RectangleF(pad, barY, fillW, barH));
            }
            g.Restore(state);
        }
    }

    internal static string FormatHms(long frames)
    {
        long total = Math.Max(0, frames) / AudioConst.SampleRate;
        long h = total / 3600;
        long m = total / 60 % 60;
        long s = total % 60;
        return $"{h:00}:{m:00}:{s:00}";
    }

    internal static string FormatMinSec(long frames)
    {
        long total = Math.Max(0, frames) / AudioConst.SampleRate;
        long h = total / 3600;
        long m = total / 60 % 60;
        long s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    internal static string FormatCompact(long frames)
    {
        double seconds = Math.Max(0, frames) / (double)AudioConst.SampleRate;
        if (seconds < 60)
        {
            int sec = (int)Math.Round(seconds);
            return $"{sec} Sek.";
        }
        double minutes = seconds / 60.0;
        if (Math.Abs(minutes - Math.Round(minutes)) < 0.02)
        {
            int m = (int)Math.Round(minutes);
            if (m >= 120 && m % 60 == 0) return $"{m / 60} Std";
            return $"{m} Min";
        }
        return minutes.ToString("0.#", German) + " Min";
    }

    internal static string FormatMinSecCeil(long frames)
    {
        long total = (Math.Max(0, frames) + AudioConst.SampleRate - 1) / AudioConst.SampleRate;
        long h = total / 3600;
        long m = total / 60 % 60;
        long s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }
}
