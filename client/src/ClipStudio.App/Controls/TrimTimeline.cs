using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

/// <summary>
/// Filmstrip-like trim timeline: shows thumbnails of the clip across the whole duration with two draggable
/// handles (start / end) and a playhead. Dragging outside the handles scrubs the playback position.
/// </summary>
internal sealed class TrimTimeline : Control
{
    private enum DragMode { None, Start, End, Playhead }

    private readonly List<Bitmap> _frames = [];
    private double _duration, _start, _end, _position;
    private DragMode _drag;
    private bool _hoverStart, _hoverEnd, _hoverAny;

    public event EventHandler? RangeChanged;
    public event EventHandler<double>? SeekRequested;

    public TrimTimeline()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Card;
        TabStop = false;
        Height = Theme.S(this, 64);
    }

    public double MinRange => 0.2;

    public double Duration
    {
        get => _duration;
        set
        {
            _duration = Math.Max(0, value);
            if (_duration > 0)
            {
                if (_end <= 0 || _end > _duration) _end = _duration;
                _start = Math.Clamp(_start, 0, Math.Max(0, _end - MinRange));
                _position = Math.Clamp(_position, 0, _duration);
            }
            Invalidate();
        }
    }

    public double StartTime
    {
        get => _start;
        set
        {
            double v = _duration > 0 ? Math.Clamp(value, 0, Math.Max(0, _end - MinRange)) : 0;
            if (Math.Abs(v - _start) < 0.0005) return;
            _start = v;
            Invalidate();
        }
    }

    public double EndTime
    {
        get => _end;
        set
        {
            double v = _duration > 0 ? Math.Clamp(value, Math.Min(_duration, _start + MinRange), _duration) : 0;
            if (Math.Abs(v - _end) < 0.0005) return;
            _end = v;
            Invalidate();
        }
    }

    public double Position
    {
        get => _position;
        set
        {
            double v = _duration > 0 ? Math.Clamp(value, 0, _duration) : 0;
            if (Math.Abs(v - _position) < 0.01) return;
            _position = v;
            Invalidate();
        }
    }

    public void ResetRange(double duration)
    {
        _duration = Math.Max(0, duration);
        _start = 0;
        _end = _duration;
        _position = 0;
        Invalidate();
    }

    public void SetFrames(IEnumerable<Bitmap> frames)
    {
        foreach (var f in _frames) { try { f.Dispose(); } catch { /* ignore */ } }
        _frames.Clear();
        _frames.AddRange(frames);
        if (_frames.Count > 0) _position = Math.Max(0, Math.Min(_position, _duration));
        Invalidate();
    }

    private int HandlePad => Theme.S(this, 9);

    private Rectangle BarRect
    {
        get
        {
            int pad = HandlePad;
            int h = Math.Max(Theme.S(this, 24), Height - Theme.S(this, 12));
            return new Rectangle(pad, (Height - h) / 2, Math.Max(10, Width - pad * 2), h);
        }
    }

    private int XForTime(double t, Rectangle bar) => bar.X + (int)Math.Round(bar.Width * (_duration > 0 ? Math.Clamp(t / _duration, 0, 1) : 0));

    private double TimeForX(int x, Rectangle bar) => _duration <= 0 ? 0 : Math.Clamp((x - bar.X) / (double)Math.Max(1, bar.Width), 0, 1) * _duration;

    private bool NearHandle(int x, int handleX, Rectangle bar)
    {
        int hit = Theme.S(this, 11);
        return Math.Abs(x - handleX) <= hit && x >= bar.X - hit - Theme.S(this, 4) && x <= bar.Right + hit + Theme.S(this, 4);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var bar = BarRect;
        float radius = Theme.S(this, 8);
        int sx = XForTime(_start, bar), ex = XForTime(_end, bar);
        using (var clip = Theme.RoundRect(new RectangleF(bar.X, bar.Y, bar.Width, bar.Height), radius))
        {
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            // Filmstrip frames
            if (_frames.Count > 0)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                float fw = bar.Width / (float)_frames.Count;
                for (int i = 0; i < _frames.Count; i++)
                {
                    var dst = new RectangleF(bar.X + i * fw, bar.Y, fw + 0.5f, bar.Height);
                    try { lock (_frames[i]) g.DrawImage(_frames[i], dst); } catch { /* ignore */ }
                }
            }
            else
            {
                using var bg = new SolidBrush(Theme.WaveBg);
                g.FillRectangle(bg, bar);
                if (_duration > 0)
                {
                    // Subtle waveform-ish placeholder while frames load / for audio-only clips
                    using var pen = new Pen(Theme.Alpha(Theme.Accent, 90), Theme.S(this, 1.5f));
                    int mid = bar.Y + bar.Height / 2;
                    var rnd = new Random(7);
                    int step = Theme.S(this, 8);
                    int amp = Math.Max(2, bar.Height / 4);
                    for (int x = bar.X + Theme.S(this, 6); x < bar.Right - Theme.S(this, 6); x += step)
                    {
                        int h = rnd.Next(amp / 3, amp);
                        g.DrawLine(pen, x, mid - h, x, mid + h);
                    }
                }
            }
            // Dim everything outside the selected range
            using (var dim = new SolidBrush(Color.FromArgb(165, 6, 9, 13)))
            {
                if (sx > bar.X) g.FillRectangle(dim, bar.X, bar.Y, sx - bar.X, bar.Height);
                if (ex < bar.Right) g.FillRectangle(dim, ex, bar.Y, bar.Right - ex, bar.Height);
            }
            // Selected range outline
            using (var pen = new Pen(Theme.Accent, Math.Max(1.6f, Theme.S(this, 2f))))
                g.DrawRectangle(pen, sx, bar.Y, Math.Max(1, ex - sx), bar.Height);
            // Playhead
            if (_duration > 0 && _position >= 0 && _position <= _duration)
            {
                int px = XForTime(_position, bar);
                using var pp = new Pen(Color.White, Math.Max(1.5f, Theme.S(this, 1.6f)));
                g.DrawLine(pp, px, bar.Y - Theme.S(this, 2), px, bar.Bottom + Theme.S(this, 2));
                using var knob = new SolidBrush(Color.White);
                g.FillEllipse(knob, px - Theme.S(this, 3.5f), bar.Y - Theme.S(this, 6), Theme.S(this, 7), Theme.S(this, 7));
            }
            g.Restore(state);
        }

        // Handles (pills with grip lines)
        int hw = Theme.S(this, 11);
        int hh = bar.Height + Theme.S(this, 8);
        int hy = bar.Y - Theme.S(this, 4);
        void DrawHandle(int hx, bool hover, bool dragging)
        {
            var r = new RectangleF(hx - hw / 2f, hy, hw, hh);
            Color fill = dragging || hover ? Theme.AccentHover : Theme.Accent;
            using var path = Theme.RoundRect(r, Theme.S(this, 5));
            using var b = new SolidBrush(fill);
            g.FillPath(b, path);
            using var gp = new Pen(Color.FromArgb(90, 6, 10, 14), Math.Max(1.2f, Theme.S(this, 1.4f))) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float cx = r.X + r.Width / 2f;
            float g1 = r.Y + r.Height * 0.32f, g2 = r.Y + r.Height * 0.68f;
            g.DrawLine(gp, cx - Theme.S(this, 1.8f), g1, cx - Theme.S(this, 1.8f), g2);
            g.DrawLine(gp, cx + Theme.S(this, 1.8f), g1, cx + Theme.S(this, 1.8f), g2);
        }
        DrawHandle(sx, _hoverStart, _drag == DragMode.Start);
        DrawHandle(ex, _hoverEnd, _drag == DragMode.End);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var bar = BarRect;
        if (_duration <= 0) { Cursor = Cursors.Default; return; }
        int sx = XForTime(_start, bar), ex = XForTime(_end, bar);
        if (_drag != DragMode.None)
        {
            if (_drag == DragMode.Start)
            {
                double max = Math.Max(0, _end - MinRange);
                double v = Math.Clamp(TimeForX(e.X, bar), 0, max);
                if (Math.Abs(v - _start) > 0.0005) { _start = v; RangeChanged?.Invoke(this, EventArgs.Empty); }
            }
            else if (_drag == DragMode.End)
            {
                double min = Math.Min(_duration, _start + MinRange);
                double v = Math.Clamp(TimeForX(e.X, bar), min, _duration);
                if (Math.Abs(v - _end) > 0.0005) { _end = v; RangeChanged?.Invoke(this, EventArgs.Empty); }
            }
            else
            {
                double v = TimeForX(e.X, bar);
                _position = v;
                SeekRequested?.Invoke(this, v);
            }
            Invalidate();
            return;
        }
        bool hs = NearHandle(e.X, sx, bar);
        bool he = !hs && NearHandle(e.X, ex, bar);
        bool any = !hs && !he && bar.Contains(e.Location);
        if (hs != _hoverStart || he != _hoverEnd || any != _hoverAny)
        {
            _hoverStart = hs;
            _hoverEnd = he;
            _hoverAny = any;
            Invalidate();
        }
        Cursor = hs || he ? Cursors.SizeWE : any ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverStart || _hoverEnd || _hoverAny)
        {
            _hoverStart = _hoverEnd = _hoverAny = false;
            if (_drag == DragMode.None) Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0203) m.Msg = 0x0201;
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _duration <= 0) return;
        Focus();
        var bar = BarRect;
        int sx = XForTime(_start, bar), ex = XForTime(_end, bar);
        if (NearHandle(e.X, sx, bar)) _drag = DragMode.Start;
        else if (NearHandle(e.X, ex, bar)) _drag = DragMode.End;
        else if (e.X >= bar.X - HandlePad && e.X <= bar.Right + HandlePad)
        {
            _drag = DragMode.Playhead;
            double v = TimeForX(e.X, bar);
            _position = v;
            SeekRequested?.Invoke(this, v);
        }
        else return;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == DragMode.None) return;
        _drag = DragMode.None;
        Capture = false;
        Cursor = Cursors.Default;
        RangeChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in _frames) { try { f.Dispose(); } catch { /* ignore */ } }
            _frames.Clear();
        }
        base.Dispose(disposing);
    }
}
