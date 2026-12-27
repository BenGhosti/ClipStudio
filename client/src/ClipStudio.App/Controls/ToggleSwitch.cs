using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

internal class ToggleSwitch : Control
{
    private bool _checked;
    private float _anim;
    private bool _hover;
    private readonly System.Windows.Forms.Timer _animTimer;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            if (IsHandleCreated)
            {
                _animTimer.Start();
            }
            else
            {
                _anim = _checked ? 1f : 0f;
            }
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        Size = new Size(Theme.S(this, 36), Theme.S(this, 20));
        TabStop = true;
        Cursor = Cursors.Hand;
        _animTimer = new System.Windows.Forms.Timer { Interval = 15 };
        _animTimer.Tick += (_, _) =>
        {
            float target = _checked ? 1f : 0f;
            float step = 0.16f;
            if (Math.Abs(_anim - target) <= step)
            {
                _anim = target;
                _animTimer.Stop();
            }
            else
            {
                _anim += Math.Sign(target - _anim) * step;
            }
            Invalidate();
        };
    }

    protected override void WndProc(ref Message m)
    {
        // Fast repeated clicks arrive as WM_LBUTTONDBLCLK; treat them as normal clicks so every tap toggles.
        if (m.Msg == 0x0203) m.Msg = 0x0201;
        base.WndProc(ref m);
    }

    public void SetCheckedSilent(bool value)
    {
        _checked = value;
        _anim = value ? 1f : 0f;
        _animTimer.Stop();
        Invalidate();
    }

    protected override void OnClick(EventArgs e)
    {
        if (Enabled) Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) Focus();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            if (Enabled) Checked = !Checked;
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // in OnPaint
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float pad = 1.5f;
        var track = new RectangleF(pad, pad, Width - pad * 2f, Height - pad * 2f);
        float radius = track.Height / 2f;

        Color offFill = Theme.Input;
        Color offBorder = Enabled ? Theme.Border : Theme.BorderSoft;
        Color onFill = Enabled ? Theme.Accent : Theme.Alpha(Theme.Accent, 80);
        Color fill = Theme.Blend(offFill, onFill, _anim);
        Color border = Theme.Blend(offBorder, Theme.Accent, _anim);

        using (var path = Theme.RoundRect(track, radius))
        {
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, path);
            using var pen = new Pen(Enabled ? border : Theme.BorderSoft, 1.2f);
            g.DrawPath(pen, path);
        }

        float knobD = track.Height - Theme.S(this, 6);
        float knobX = track.X + Theme.S(this, 3) + _anim * (track.Width - knobD - Theme.S(this, 6));
        float knobY = track.Y + (track.Height - knobD) / 2f;
        var knobRect = new RectangleF(knobX, knobY, knobD, knobD);
        using (var shadow = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
        {
            g.FillEllipse(shadow, knobX, knobY + Theme.F(this, 1f), knobD, knobD);
        }
        using (var kb = new SolidBrush(Enabled ? Color.White : Color.FromArgb(170, 190, 205, 220)))
        {
            g.FillEllipse(kb, knobRect);
        }

        if (_hover && Enabled)
        {
            using var hp = new Pen(Theme.Alpha(Theme.Accent, 70), 1.2f);
            g.DrawEllipse(hp, knobX - Theme.F(this, 1.5f), knobY - Theme.F(this, 1.5f), knobD + Theme.F(this, 3f), knobD + Theme.F(this, 3f));
        }

        if (Focused && ShowFocusCues)
        {
            var fr = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.DrawRound(g, Theme.Accent, 1.4f, fr, radius + 1);
        }
    }
}
