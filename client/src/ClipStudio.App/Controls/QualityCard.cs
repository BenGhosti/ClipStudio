using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

/// <summary>Karte für Codec, Encoder, Qualitäts-Preset/Custom-Bitrate, Clip-Länge und Ampel-Bewertung.</summary>
internal sealed class QualityCard : RoundedPanel
{
    private static readonly int[] ClipSecondsList = [30, 60, 120, 180, 300, 600, 900, 1200, 1800, 2700, 3600, 5400, 7200];
    private static readonly string[] ClipLabels = ["0:30 min", "1 min", "2 min", "3 min", "5 min (default)", "10 min", "15 min", "20 min", "30 min", "45 min", "1 hour", "1.5 hours", "2 hours"];
    private static readonly int[] AudioKbpsList = [96, 128, 160, 192, 256];

    private readonly DropdownBox _codecBox, _encoderBox, _presetBox, _clipBox, _fpsBox, _audioCodecBox, _audioBitrateBox, _scaleBox;
    private readonly NumericStepper _customBitrate;
    private bool _loading;
    private bool _locked;
    private bool _videoEnabled = true;
    private List<MonitorInfo> _monitors = [];
    private QualityAssessment _assessment = new() { Rating = QualityRating.Green, Text = "–" };
    private string _encoderInfo = "Encoder: Auto (detected at start)";
    private bool _encoderWarn;

    public event EventHandler? Changed;

    public int SelectedClipSeconds
    {
        get
        {
            int i = _clipBox.SelectedIndex;
            return i >= 0 && i < ClipSecondsList.Length ? ClipSecondsList[i] : 300;
        }
    }

    public QualityCard()
    {
        FillColor = Theme.Card;
        BorderColor = Theme.Border;
        Radius = 18;

        _codecBox = MakeDropdown();
        _encoderBox = MakeDropdown();
        _presetBox = MakeDropdown();
        _clipBox = MakeDropdown();
        _fpsBox = MakeDropdown();
        _audioCodecBox = MakeDropdown();
        _audioBitrateBox = MakeDropdown();
        _scaleBox = MakeDropdown();
        _customBitrate = new NumericStepper { BackColor = Theme.Card, Minimum = 1, Maximum = 100, Step = 0.5, Unit = "", Format = "0.#" };

        _codecBox.SetItems(["H.264", "H.265 / HEVC", "AV1"], 1);
        _encoderBox.SetItems(["Automatic", "Hardware", "Software"], 0);
        _presetBox.SetItems(["Space-saving", "Balanced (default)", "High quality", "Custom"], 1);
        _clipBox.SetItems(ClipLabels, 4);
        _fpsBox.SetItems(["30 fps", "60 fps"], 1);
        _audioCodecBox.SetItems(["Opus (small)", "AAC (compatible)", "FLAC (lossless)"], 0);
        _audioBitrateBox.SetItems(["96 kbit/s", "128 kbit/s", "160 kbit/s", "192 kbit/s", "256 kbit/s"], 1);
        _scaleBox.SetItems(["100%", "75%", "50%"], 0);

        Controls.AddRange([_codecBox, _encoderBox, _presetBox, _clipBox, _fpsBox, _audioCodecBox, _audioBitrateBox, _scaleBox, _customBitrate]);

        _codecBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _encoderBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _presetBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _clipBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _fpsBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _audioCodecBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _audioBitrateBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _scaleBox.SelectedIndexChanged += (_, _) => OnControlChanged();
        _customBitrate.ValueChanged += (_, _) => OnControlChanged();
    }

    private static DropdownBox MakeDropdown() => new() { BackColor = Theme.Card };

    private void OnControlChanged()
    {
        if (_loading) return;
        UpdateDependentStates();
        Recompute();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void LoadFrom(VideoSettings v, int clipSeconds, IEnumerable<MonitorInfo> monitors)
    {
        _loading = true;
        _monitors = monitors.ToList();
        _codecBox.SelectIndexSilent((int)v.Codec);
        _encoderBox.SelectIndexSilent((int)v.EncoderMode);
        _presetBox.SelectIndexSilent((int)v.Preset);
        int ci = Array.IndexOf(ClipSecondsList, clipSeconds);
        if (ci < 0) ci = 4;
        _clipBox.SelectIndexSilent(ci);
        _fpsBox.SelectIndexSilent(v.Fps >= 45 ? 1 : 0);
        _audioCodecBox.SelectIndexSilent((int)v.AudioCodec);
        int bi = Array.IndexOf(AudioKbpsList, v.AudioBitrateKbps);
        if (bi < 0) bi = 1;
        _audioBitrateBox.SelectIndexSilent(bi);
        _scaleBox.SelectIndexSilent(v.Scale >= 0.875 ? 0 : (v.Scale >= 0.625 ? 1 : 2));
        _customBitrate.SetValueSilent(Math.Clamp(v.CustomBitrateMbps, 1, 100));
        _loading = false;
        UpdateDependentStates();
        Recompute();
    }

    public void ApplyTo(VideoSettings v)
    {
        v.Codec = (VideoCodecKind)Math.Clamp(_codecBox.SelectedIndex, 0, 2);
        v.EncoderMode = (EncoderMode)Math.Clamp(_encoderBox.SelectedIndex, 0, 2);
        v.Preset = (QualityPreset)Math.Clamp(_presetBox.SelectedIndex, 0, 3);
        v.Fps = _fpsBox.SelectedIndex == 0 ? 30 : 60;
        v.AudioCodec = (AudioCodecKind)Math.Clamp(_audioCodecBox.SelectedIndex, 0, 2);
        v.AudioBitrateKbps = AudioKbpsList[Math.Clamp(_audioBitrateBox.SelectedIndex, 0, AudioKbpsList.Length - 1)];
        v.Scale = _scaleBox.SelectedIndex switch { 1 => 0.75, 2 => 0.5, _ => 1.0 };
        v.CustomBitrateMbps = (int)Math.Round(_customBitrate.Value);
        v.ClipLengthSeconds = SelectedClipSeconds;
    }

    public void RefreshFor(VideoSettings v, IEnumerable<MonitorInfo> selectedMonitors, bool videoEnabled)
    {
        _monitors = selectedMonitors.ToList();
        _videoEnabled = videoEnabled;
        _loading = true;
        _codecBox.SelectIndexSilent((int)v.Codec);
        _encoderBox.SelectIndexSilent((int)v.EncoderMode);
        _presetBox.SelectIndexSilent((int)v.Preset);
        _fpsBox.SelectIndexSilent(v.Fps >= 45 ? 1 : 0);
        _audioCodecBox.SelectIndexSilent((int)v.AudioCodec);
        _scaleBox.SelectIndexSilent(v.Scale >= 0.875 ? 0 : (v.Scale >= 0.625 ? 1 : 2));
        _scaleBox.Enabled = videoEnabled && !_locked;
        _loading = false;
        UpdateDependentStates();
        Recompute();
    }

    private void UpdateDependentStates()
    {
        bool custom = _presetBox.SelectedIndex == 3;
        _customBitrate.Enabled = custom && !_locked;
        bool flac = _audioCodecBox.SelectedIndex == 2;
        _audioBitrateBox.Enabled = !flac && !_locked;
        _audioCodecBox.Enabled = !_locked;
        _audioBitrateBox.SelectedIndex = _audioBitrateBox.SelectedIndex;
        _customBitrate.Invalidate();
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        _codecBox.Enabled = !locked;
        _encoderBox.Enabled = !locked;
        _presetBox.Enabled = !locked;
        _clipBox.Enabled = !locked;
        _fpsBox.Enabled = !locked;
        _audioCodecBox.Enabled = !locked;
        _scaleBox.Enabled = !locked && _videoEnabled;
        UpdateDependentStates();
    }

    public void SetEncoderInfo(string text, bool warning)
    {
        _encoderInfo = text;
        _encoderWarn = warning;
        Invalidate();
    }

    private void Recompute()
    {
        var v = new VideoSettings();
        ApplyTo(v);
        var mon = _monitors.OrderByDescending(m => (long)m.Width * m.Height).FirstOrDefault()
                  ?? new MonitorInfo { Width = 1920, Height = 1080, Label = "Main Monitor" };
        var (w, h) = QualityAdvisor.GetOutputSize(mon, v.Scale);
        double bitrate = QualityAdvisor.GetBitrateMbps(v.Codec, v.Preset, v.CustomBitrateMbps, w, h, v.Fps);
        _assessment = QualityAdvisor.Evaluate(v.Codec, w, h, v.Fps, bitrate, v.AudioBitrateKbps, v.AudioCodec, SelectedClipSeconds,
            _videoEnabled ? Math.Max(1, _monitors.Count) : 0, includeVideoRam: _videoEnabled);
        Invalidate();
    }

    /// <summary>
    /// Berechnet Spaltenpositionen für Reihe 1 (Codec, Encoder, Quality, Custom-Bitrate) und Reihe 2
    /// (Clip-Länge, FPS, Audio-Codec, Audio-Bitrate, Skalierung). Ab einer Breite unter 720 logisch wird die
    /// kompakte Variante verwendet, damit bei 125/150 % Skalierung oder schmalem Fenster nichts überlappt.
    /// </summary>
    private void ComputeLayout(out Rectangle[] boxes, out Rectangle[] labels)
    {
        bool compact = Width < S(720);
        int pad = S(14), y1 = S(34), y2 = S(68), h = S(27);
        Rectangle R(int x, int y, int w) => new(S(x), S(y), S(w), h);
        Rectangle Fit(Rectangle r) { r.X = Math.Min(r.X, Width - pad - r.Width); return r; }
        boxes = new Rectangle[9];
        labels = new Rectangle[7];
        if (!compact)
        {
            // Reihe 1: Codec(52) Encoder(222) Quality(376) Custom(518)
            labels[0] = R(14, 34, 38); boxes[0] = R(52, 34, 112);
            labels[1] = R(170, 34, 52); boxes[1] = R(222, 34, 100);
            labels[2] = R(328, 34, 48); boxes[2] = R(376, 34, 136);
            boxes[3] = Fit(R(518, 34, 112));
            // Reihe 2: Clip(110) FPS(242) Audio(354) Bitrate(456) Scale(582)
            labels[3] = R(14, 68, 94); boxes[4] = R(110, 68, 100);
            labels[4] = R(216, 68, 26); boxes[5] = R(242, 68, 70);
            labels[5] = R(318, 68, 36); boxes[6] = R(354, 68, 96);
            boxes[7] = R(456, 68, 84);
            labels[6] = R(546, 68, 36); boxes[8] = Fit(R(582, 68, 76));
        }
        else
        {
            // Kompakt (< 720 logisch)
            labels[0] = R(14, 34, 34); boxes[0] = R(48, 34, 104);
            labels[1] = R(158, 34, 48); boxes[1] = R(206, 34, 92);
            labels[2] = R(304, 34, 42); boxes[2] = R(346, 34, 122);
            boxes[3] = Fit(R(474, 34, 104));
            labels[3] = R(14, 68, 62); boxes[4] = R(76, 68, 98);
            labels[4] = R(180, 68, 24); boxes[5] = R(204, 68, 64);
            labels[5] = R(274, 68, 32); boxes[6] = R(306, 68, 92);
            boxes[7] = R(402, 68, 80);
            labels[6] = R(488, 68, 32); boxes[8] = Fit(R(520, 68, 70));
        }
    }

    private int S(float px) => Theme.S(this, px);

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_codecBox is null || _customBitrate is null || _encoderBox is null || _presetBox is null || _clipBox is null || _fpsBox is null ||
            _audioCodecBox is null || _audioBitrateBox is null || _scaleBox is null) return;
        ComputeLayout(out var boxes, out _);
        _codecBox.Bounds = boxes[0];
        _encoderBox.Bounds = boxes[1];
        _presetBox.Bounds = boxes[2];
        _customBitrate.Bounds = boxes[3];
        _clipBox.Bounds = boxes[4];
        _fpsBox.Bounds = boxes[5];
        _audioCodecBox.Bounds = boxes[6];
        _audioBitrateBox.Bounds = boxes[7];
        _scaleBox.Bounds = boxes[8];
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 14);
        TextRenderer.DrawText(g, "VIDEO, QUALITY & CLIP LENGTH", Theme.FontSection, new Rectangle(pad, Theme.S(this, 10), Width / 2, Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
        var encRect = new Rectangle(Width / 2 - Theme.S(this, 40), Theme.S(this, 10), Width / 2 - pad + Theme.S(this, 40), Theme.S(this, 16));
        TextRenderer.DrawText(g, _encoderInfo, Theme.FontTiny, encRect, _encoderWarn ? Theme.Amber : Theme.TextMuted, Theme.RightCenter);

        if (_codecBox is not null && _customBitrate is not null && _clipBox is not null)
        {
            ComputeLayout(out var boxes, out var labels);
            bool compact = Width < S(720);
            DrawLabel(g, "Codec", labels[0].X, labels[0].Y, labels[0].Width, labels[0].Height);
            DrawLabel(g, "Encoder", labels[1].X, labels[1].Y, labels[1].Width, labels[1].Height);
            DrawLabel(g, "Quality", labels[2].X, labels[2].Y, labels[2].Width, labels[2].Height);
            // "Mbit/s" nach Custom-Stepper, falls Platz ist
            if (_presetBox.SelectedIndex == 3)
            {
                var cr = _customBitrate.Bounds;
                int mw = Theme.S(this, 40);
                if (cr.Right + Theme.S(this, 4) + mw <= Width - Theme.S(this, 6))
                    DrawLabel(g, "Mbit/s", cr.Right + Theme.S(this, 4), cr.Y, mw, cr.Height);
            }
            DrawLabel(g, compact ? "Clip" : "Clip length (F9)", labels[3].X, labels[3].Y, labels[3].Width, labels[3].Height);
            DrawLabel(g, "FPS", labels[4].X, labels[4].Y, labels[4].Width, labels[4].Height);
            DrawLabel(g, "Audio", labels[5].X, labels[5].Y, labels[5].Width, labels[5].Height);
            DrawLabel(g, "Scale", labels[6].X, labels[6].Y, labels[6].Width, labels[6].Height);
        }

        // Ampel
        int ty = Theme.S(this, 106);
        Color col = _assessment.Rating switch { QualityRating.Green => Theme.Green, QualityRating.Yellow => Theme.Amber, _ => Theme.Red };
        float dot = Theme.F(this, 13f);
        float dx = pad + Theme.S(this, 2), dy = ty + Theme.S(this, 4);
        using (var glow = new SolidBrush(Theme.Alpha(col, 46))) g.FillEllipse(glow, dx - Theme.S(this, 4), dy - Theme.S(this, 4), dot + Theme.S(this, 8), dot + Theme.S(this, 8));
        using (var db = new SolidBrush(col)) g.FillEllipse(db, dx, dy, dot, dot);
        string ratingWord = _assessment.Rating switch { QualityRating.Green => "REASONABLE", QualityRating.Yellow => "BORDERLINE", _ => "NOT RECOMMENDED" };
        int tx = (int)(dx + dot + Theme.S(this, 12));
        TextRenderer.DrawText(g, ratingWord + " - " + _assessment.Text, Theme.FontLabel, new Rectangle(tx, ty, Width - tx - pad, Theme.S(this, 20)), col, Theme.LeftCenter);
        TextRenderer.DrawText(g, _assessment.Summary, Theme.FontSmall, new Rectangle(tx, ty + Theme.S(this, 20), Width - tx - pad, Theme.S(this, 18)), Theme.Text, Theme.LeftCenter);

        int hy = Theme.S(this, 154);
        string hint = _videoEnabled
            ? "Master: 1 MKV · video (stream copy) + 5 audio tracks (Mix, Microphone, Discord, Spotify, PC Audio) · buffer in RAM"
            : "Video is disabled (audio only): master MKV with 5 audio tracks · buffer in RAM";
        TextRenderer.DrawText(g, hint, Theme.FontTiny, new Rectangle(pad, hy, Width - pad * 2, Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "RAM estimate = 5 raw audio tracks (float32) + video ring + app/encoder overhead. Traffic light rates bitrate per pixel/frame.", Theme.FontTiny, new Rectangle(pad, hy + Theme.S(this, 18), Width - pad * 2, Theme.S(this, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private static void DrawLabel(Graphics g, string text, int x, int y, int w, int h) =>
        TextRenderer.DrawText(g, text, Theme.FontSmall, new Rectangle(x, y, w, h), Theme.TextMuted, Theme.LeftCenter);
}
