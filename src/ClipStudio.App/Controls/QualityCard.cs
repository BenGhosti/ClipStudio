using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

/// <summary>Karte für Codec, Encoder, Qualitäts-Preset/Custom-Bitrate, Clip-Länge und Ampel-Bewertung.</summary>
internal sealed class QualityCard : RoundedPanel
{
    private static readonly int[] ClipSecondsList = [30, 60, 120, 180, 300, 600, 900, 1200, 1800, 2700, 3600, 5400, 7200];
    private static readonly string[] ClipLabels = ["0:30 Min", "1 Min", "2 Min", "3 Min", "5 Min (Standard)", "10 Min", "15 Min", "20 Min", "30 Min", "45 Min", "1 Stunde", "1,5 Stunden", "2 Stunden"];
    private static readonly int[] AudioKbpsList = [96, 128, 160, 192, 256];

    private readonly DropdownBox _codecBox, _encoderBox, _presetBox, _clipBox, _fpsBox, _audioCodecBox, _audioBitrateBox, _scaleBox;
    private readonly NumericStepper _customBitrate;
    private bool _loading;
    private bool _locked;
    private bool _videoEnabled = true;
    private List<MonitorInfo> _monitors = [];
    private QualityAssessment _assessment = new() { Rating = QualityRating.Green, Text = "–" };
    private string _encoderInfo = "Encoder: Auto (wird beim Start erkannt)";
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
        _encoderBox.SetItems(["Automatisch", "Hardware", "Software"], 0);
        _presetBox.SetItems(["Platzsparend", "Ausgewogen (Standard)", "Hohe Qualität", "Benutzerdefiniert"], 1);
        _clipBox.SetItems(ClipLabels, 4);
        _fpsBox.SetItems(["30 fps", "60 fps"], 1);
        _audioCodecBox.SetItems(["Opus (klein)", "AAC (kompatibel)", "FLAC (verlustfrei)"], 0);
        _audioBitrateBox.SetItems(["96 kbit/s", "128 kbit/s", "160 kbit/s", "192 kbit/s", "256 kbit/s"], 1);
        _scaleBox.SetItems(["100 % (nativ)", "75 %", "50 %"], 0);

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
                  ?? new MonitorInfo { Width = 1920, Height = 1080, Label = "Hauptmonitor" };
        var (w, h) = QualityAdvisor.GetOutputSize(mon, v.Scale);
        double bitrate = QualityAdvisor.GetBitrateMbps(v.Codec, v.Preset, v.CustomBitrateMbps, w, h, v.Fps);
        _assessment = QualityAdvisor.Evaluate(v.Codec, w, h, v.Fps, bitrate, v.AudioBitrateKbps, v.AudioCodec, SelectedClipSeconds, Math.Max(1, _monitors.Count));
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_codecBox is null || _customBitrate is null) return;
        int pad = Theme.S(this, 14);
        int y1 = Theme.S(this, 34), y2 = Theme.S(this, 68), h = Theme.S(this, 27);
        // Reihe 1: Codec, Encoder, Qualität, Custom-Bitrate
        int x = pad;
        x += Theme.S(this, 42);
        _codecBox.Bounds = new Rectangle(x, y1, Theme.S(this, 118), h); x += Theme.S(this, 118) + Theme.S(this, 8);
        x += Theme.S(this, 58);
        _encoderBox.Bounds = new Rectangle(x, y1, Theme.S(this, 106), h); x += Theme.S(this, 106) + Theme.S(this, 8);
        x += Theme.S(this, 54);
        _presetBox.Bounds = new Rectangle(x, y1, Theme.S(this, 144), h); x += Theme.S(this, 144) + Theme.S(this, 8);
        _customBitrate.Bounds = new Rectangle(Math.Min(x, Width - pad - Theme.S(this, 124)), y1, Theme.S(this, 124), h);

        // Reihe 2: Clip-Länge, FPS, Audio-Codec, Audio-Bitrate, Skalierung
        x = pad;
        x += Theme.S(this, 90);
        _clipBox.Bounds = new Rectangle(x, y2, Theme.S(this, 106), h); x += Theme.S(this, 106) + Theme.S(this, 10);
        x += Theme.S(this, 28);
        _fpsBox.Bounds = new Rectangle(x, y2, Theme.S(this, 66), h); x += Theme.S(this, 66) + Theme.S(this, 10);
        x += Theme.S(this, 40);
        _audioCodecBox.Bounds = new Rectangle(x, y2, Theme.S(this, 106), h); x += Theme.S(this, 106) + Theme.S(this, 6);
        _audioBitrateBox.Bounds = new Rectangle(x, y2, Theme.S(this, 92), h); x += Theme.S(this, 92) + Theme.S(this, 10);
        x += Theme.S(this, 62);
        _scaleBox.Bounds = new Rectangle(Math.Min(x, Width - pad - Theme.S(this, 92)), y2, Theme.S(this, 92), h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 14);
        TextRenderer.DrawText(g, "VIDEO, QUALITÄT & CLIP-LÄNGE", Theme.FontSection, new Rectangle(pad, Theme.S(this, 10), Width / 2, Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
        var encRect = new Rectangle(Width / 2 - Theme.S(this, 40), Theme.S(this, 10), Width / 2 - pad + Theme.S(this, 40), Theme.S(this, 16));
        TextRenderer.DrawText(g, _encoderInfo, Theme.FontTiny, encRect, _encoderWarn ? Theme.Amber : Theme.TextMuted, Theme.RightCenter);

        int y1 = Theme.S(this, 34), y2 = Theme.S(this, 68), h = Theme.S(this, 27);
        int x = pad;
        DrawLabel(g, "Codec", x, y1, Theme.S(this, 42), h);
        x += Theme.S(this, 42) + Theme.S(this, 118) + Theme.S(this, 8);
        DrawLabel(g, "Encoder", x, y1, Theme.S(this, 58), h);
        x += Theme.S(this, 58) + Theme.S(this, 106) + Theme.S(this, 8);
        DrawLabel(g, "Qualität", x, y1, Theme.S(this, 54), h);
        // "Mbit/s" nach Custom-Stepper
        if (_presetBox.SelectedIndex == 3)
        {
            var cr = _customBitrate.Bounds;
            DrawLabel(g, "Mbit/s", cr.Right + Theme.S(this, 4), y1, Theme.S(this, 44), h);
        }

        x = pad;
        DrawLabel(g, "Clip-Länge (F9)", x, y2, Theme.S(this, 90), h);
        x += Theme.S(this, 90) + Theme.S(this, 106) + Theme.S(this, 10);
        DrawLabel(g, "FPS", x, y2, Theme.S(this, 28), h);
        x += Theme.S(this, 28) + Theme.S(this, 66) + Theme.S(this, 10);
        DrawLabel(g, "Audio", x, y2, Theme.S(this, 40), h);
        x += Theme.S(this, 40) + Theme.S(this, 106) + Theme.S(this, 6) + Theme.S(this, 92) + Theme.S(this, 10);
        DrawLabel(g, "Skalierung", x, y2, Theme.S(this, 62), h);

        // Ampel
        int ty = Theme.S(this, 106);
        Color col = _assessment.Rating switch { QualityRating.Green => Theme.Green, QualityRating.Yellow => Theme.Amber, _ => Theme.Red };
        float dot = Theme.F(this, 13f);
        float dx = pad + Theme.S(this, 2), dy = ty + Theme.S(this, 4);
        using (var glow = new SolidBrush(Theme.Alpha(col, 46))) g.FillEllipse(glow, dx - Theme.S(this, 4), dy - Theme.S(this, 4), dot + Theme.S(this, 8), dot + Theme.S(this, 8));
        using (var db = new SolidBrush(col)) g.FillEllipse(db, dx, dy, dot, dot);
        string ratingWord = _assessment.Rating switch { QualityRating.Green => "SINNVOLL", QualityRating.Yellow => "GRENZWERTIG", _ => "NICHT EMPFOHLEN" };
        int tx = (int)(dx + dot + Theme.S(this, 12));
        TextRenderer.DrawText(g, ratingWord + " - " + _assessment.Text, Theme.FontLabel, new Rectangle(tx, ty, Width - tx - pad, Theme.S(this, 20)), col, Theme.LeftCenter);
        TextRenderer.DrawText(g, _assessment.Summary, Theme.FontSmall, new Rectangle(tx, ty + Theme.S(this, 20), Width - tx - pad, Theme.S(this, 18)), Theme.Text, Theme.LeftCenter);

        int hy = Theme.S(this, 154);
        string hint = _videoEnabled
            ? "Master: 1 MKV · Video (Stream-Copy) + 4 Audiospuren (Mix, Mikrofon, Discord, PC-Audio) · Puffer im RAM"
            : "Video ist deaktiviert (nur Audio): Master-MKV mit 4 Audiospuren · Puffer im RAM";
        TextRenderer.DrawText(g, hint, Theme.FontTiny, new Rectangle(pad, hy, Width - pad * 2, Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Preset \"Ausgewogen\" ist Standard; Custom erlaubt eigene Bitrate. Die Ampel bewertet Bitrate pro Pixel/Frame.", Theme.FontTiny, new Rectangle(pad, hy + Theme.S(this, 18), Width - pad * 2, Theme.S(this, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private static void DrawLabel(Graphics g, string text, int x, int y, int w, int h) =>
        TextRenderer.DrawText(g, text, Theme.FontSmall, new Rectangle(x, y, w, h), Theme.TextMuted, Theme.LeftCenter);
}
