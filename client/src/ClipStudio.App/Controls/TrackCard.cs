using System.Drawing.Drawing2D;
using ClipStudio.Core;

namespace ClipStudio.App.Controls;

internal sealed class TrackCard : RoundedPanel
{
    private readonly TrackKind _track;
    private readonly Color _accent;
    private readonly ToggleSwitch _toggle;
    private readonly GainSlider _slider;
    private readonly DropdownBox? _dropdown;

    private bool _devicesAvailable = true;
    private bool _locked;
    private string _infoText = string.Empty;
    private Color _infoColor = Theme.TextMuted;
    private Color _infoDotColor = Theme.TextMuted;
    private bool _showInfoDot;

    private float _level;
    private float _peakHold;
    private DateTime _peakHoldAt = DateTime.MinValue;
    private bool _showMeter;

    public event EventHandler? EnabledChangedByUser;
    public event EventHandler? GainChanged;
    public event EventHandler? DeviceChanged;

    public TrackKind Track => _track;
    public bool IsTrackEnabled => _toggle.Checked;
    public int GainPercent => _slider.Value;
    public int SelectedDeviceIndex => _dropdown?.SelectedIndex ?? -1;
    public bool HasDeviceDropdown => _dropdown != null;

    private string TrackTitle => AudioConst.TrackDisplayNames[(int)_track];

    public TrackCard(TrackKind track)
    {
        _track = track;
        _accent = Theme.TrackColors[(int)track];
        FillColor = Theme.Card;
        BorderColor = Theme.Border;
        BorderWidth = 1f;
        Radius = 15;
        Height = Theme.S(this, 98);

        _toggle = new ToggleSwitch { BackColor = Theme.Card };
        Controls.Add(_toggle);

        _slider = new GainSlider { BackColor = Theme.Card, AccentColor = _accent };
        Controls.Add(_slider);

        if (track == TrackKind.Mic)
        {
            _dropdown = new DropdownBox { BackColor = Theme.Card };
            Controls.Add(_dropdown);
            _dropdown.SelectedIndexChanged += (_, _) => DeviceChanged?.Invoke(this, EventArgs.Empty);
        }

        _toggle.CheckedChanged += (_, _) =>
        {
            _level = 0f;
            _peakHold = 0f;
            UpdateEnabledVisuals();
            EnabledChangedByUser?.Invoke(this, EventArgs.Empty);
        };
        _slider.ValueChanged += (_, _) =>
        {
            Invalidate();
            GainChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public void InitializeState(bool enabled, int gainPercent)
    {
        _toggle.SetCheckedSilent(enabled);
        _slider.SetValueSilent(Math.Clamp(gainPercent, 0, 200));
        UpdateEnabledVisuals();
    }

    public void SetDevices(IEnumerable<string> names, int selectedIndex)
    {
        if (_dropdown == null) return;
        var list = names.ToList();
        _devicesAvailable = list.Count > 0;
        if (!_devicesAvailable)
        {
            _dropdown.SetItems(["No microphone found"], 0, raiseEvent: false);
        }
        else
        {
            _dropdown.SetItems(list, Math.Clamp(selectedIndex, 0, list.Count - 1), raiseEvent: false);
        }
        UpdateEnabledVisuals();
    }

    public void SelectDeviceSilent(int index)
    {
        _dropdown?.SelectIndexSilent(index);
    }

    public void SetInfo(string text, Color textColor, bool withDot = false, Color? dotColor = null)
    {
        bool changed = _infoText != text || _infoColor != textColor || _showInfoDot != withDot || _infoDotColor != (dotColor ?? textColor);
        _infoText = text;
        _infoColor = textColor;
        _showInfoDot = withDot;
        _infoDotColor = dotColor ?? textColor;
        if (changed) Invalidate();
    }

    public void SetRecordingLocked(bool locked)
    {
        _locked = locked;
        UpdateEnabledVisuals();
    }

    /// <summary>Shows the live level meter bar at the card bottom only while capture is running (hidden when idle).</summary>
    public void SetMeterVisible(bool visible)
    {
        if (_showMeter == visible) return;
        _showMeter = visible;
        if (!visible) { _level = 0f; _peakHold = 0f; }
        Invalidate();
    }

    private void UpdateEnabledVisuals()
    {
        bool en = _toggle.Checked;
        bool toggleAllowed = !_locked && (_track != TrackKind.Mic || _devicesAvailable);
        _toggle.Enabled = toggleAllowed;
        _slider.Enabled = en;
        if (_dropdown != null)
        {
            _dropdown.Enabled = en && _devicesAvailable && !_locked;
        }
        if (!en)
        {
            _level = 0f;
            _peakHold = 0f;
        }
        Invalidate();
    }

    public void SetMeter(float rawPeak)
    {
        bool en = _toggle.Checked;
        float target = 0f;
        if (en && rawPeak > 1e-6f)
        {
            double db = 20.0 * Math.Log10(Math.Min(2.0, rawPeak));
            target = (float)Math.Clamp((db + 60.0) / 60.0, 0.0, 1.0);
        }

        float before = _level;
        float beforePeak = _peakHold;

        if (target >= _level) _level = target;
        else _level += (target - _level) * 0.18f;
        if (_level < 0.002f) _level = 0f;

        var now = DateTime.UtcNow;
        if (_level >= _peakHold)
        {
            _peakHold = _level;
            _peakHoldAt = now;
        }
        else if (_peakHold > 0f && (now - _peakHoldAt).TotalMilliseconds > 650)
        {
            _peakHold = Math.Max(0f, _peakHold - 0.025f);
        }

        if (before > 0f || beforePeak > 0f || _level > 0f || _peakHold > 0f || target > 0f)
        {
            Invalidate();
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_toggle is null || _slider is null) return;
        int pad = Theme.S(this, 14);
        _toggle.Location = new Point(Width - pad - _toggle.Width, Theme.S(this, 15));

        if (_dropdown != null)
        {
            int w = Math.Max(Theme.S(this, 100), Width - Theme.S(this, 54) - pad);
            _dropdown.Bounds = new Rectangle(Theme.S(this, 54), Theme.S(this, 37), w, Theme.S(this, 27));
        }

        int sliderW = Math.Max(Theme.S(this, 60), Width - Theme.S(this, 54) - Theme.S(this, 52) - pad);
        _slider.Bounds = new Rectangle(Theme.S(this, 54), Theme.S(this, 68), sliderW, Theme.S(this, 22));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool en = _toggle.Checked;
        int pad = Theme.S(this, 14);
        Color accent = en ? _accent : Theme.Blend(_accent, Theme.Card, 0.62f);

        // Icon-Badge
        var badgeRect = new RectangleF(pad, Theme.S(this, 12), Theme.S(this, 30), Theme.S(this, 30));
        Theme.FillRound(g, Theme.Alpha(accent, en ? 34 : 20), badgeRect, Theme.S(this, 9));
        Theme.DrawRound(g, Theme.Alpha(accent, en ? 70 : 38), 1f, badgeRect, Theme.S(this, 9));

        AppIcon icon = _track switch
        {
            TrackKind.Mic => AppIcon.Mic,
            TrackKind.Discord => AppIcon.Chat,
            TrackKind.Spotify => AppIcon.MusicNote,
            _ => AppIcon.Speaker
        };
        var iconRect = new RectangleF(badgeRect.X + Theme.S(this, 7), badgeRect.Y + Theme.S(this, 7), Theme.S(this, 16), Theme.S(this, 16));
        Theme.DrawIcon(g, icon, iconRect, accent);

        // Titel
        int titleLeft = Theme.S(this, 54);
        int titleRight = Width - pad - _toggle.Width - Theme.S(this, 8);
        var titleRect = new Rectangle(titleLeft, Theme.S(this, 11), Math.Max(10, titleRight - titleLeft), Theme.S(this, 23));
        TextRenderer.DrawText(g, TrackTitle, Theme.FontTitle, titleRect, en ? Theme.Text : Theme.TextMuted, Theme.LeftCenter);

        // Info-Zeile (Discord / PC-Audio)
        if (_dropdown == null)
        {
            int infoX = titleLeft;
            int rowTop = Theme.S(this, 37);
            int rowH = Theme.S(this, 25);
            if (_showInfoDot)
            {
                float dot = Theme.F(this, 6f);
                using var dotBrush = new SolidBrush(en ? _infoDotColor : Theme.Blend(_infoDotColor, Theme.Card, 0.5f));
                g.FillEllipse(dotBrush, infoX, rowTop + (rowH - dot) / 2f, dot, dot);
                infoX += Theme.S(this, 12);
            }
            var infoRect = new Rectangle(infoX, rowTop, Math.Max(10, Width - infoX - pad), rowH);
            Color infoColor = en ? _infoColor : Theme.Blend(_infoColor, Theme.Card, 0.45f);
            TextRenderer.DrawText(g, _infoText, Theme.FontSmall, infoRect, infoColor, Theme.LeftCenter);
        }

        // Prozentwert
        string percent = _slider.Value + "%";
        var pctRect = new Rectangle(Width - pad - Theme.S(this, 46), Theme.S(this, 68), Theme.S(this, 46), Theme.S(this, 22));
        TextRenderer.DrawText(g, percent, Theme.FontLabel, pctRect, en ? Theme.TextMuted : Theme.TextDim, Theme.RightCenter);

        // Live-Pegelbalken nur während der Aufnahme (im Idle-Zustand kein leerer Balken am Kartenboden)
        int left = Theme.S(this, 54);
        int right = Width - pad;
        int barY = Height - Theme.S(this, 7);
        int barH = Math.Max(3, Theme.S(this, 3));
        if (_showMeter && right - left > 10)
        {
            var barRect = new RectangleF(left, barY, right - left, barH);
            Theme.FillRound(g, en ? Theme.Input : Theme.Blend(Theme.Input, Theme.Card, 0.35f), barRect, barH / 2f);

            float fillW = (right - left) * _level;
            if (en && fillW > 0.5f)
            {
                var state = g.Save();
                using (var clipPath = Theme.RoundRect(barRect, barH / 2f))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    var gradRect = new RectangleF(left, barY, right - left, barH);
                    using var grad = new LinearGradientBrush(gradRect, accent, Theme.Red, 0f);
                    grad.InterpolationColors = new ColorBlend
                    {
                        Colors = [accent, accent, Theme.Amber, Theme.Red],
                        Positions = [0f, 0.60f, 0.82f, 1f]
                    };
                    g.FillRectangle(grad, new RectangleF(left, barY, Math.Max(barH, fillW), barH));
                }
                g.Restore(state);
            }

            if (en && _peakHold > 0.015f)
            {
                float px = left + (right - left) * _peakHold;
                using var peakPen = new Pen(Theme.Alpha(Color.White, 200), Math.Max(1.2f, Theme.F(this, 1.4f)));
                g.DrawLine(peakPen, px, barY - Theme.S(this, 2), px, barY + barH + Theme.S(this, 2));
            }
        }
    }
}
