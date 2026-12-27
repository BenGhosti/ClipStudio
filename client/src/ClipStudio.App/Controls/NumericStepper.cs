using System.Drawing.Drawing2D;

namespace ClipStudio.App.Controls;

/// <summary>Kompakter Zahlen-Stepper (z.B. Custom-Bitrate): [-] Wert [+].</summary>
internal sealed class NumericStepper : Control
{
    private double _value;
    private RectangleF _minusRect;
    private RectangleF _plusRect;
    private int _hoverPart;

    public double Minimum { get; set; } = 1;
    public double Maximum { get; set; } = 100;
    public double Step { get; set; } = 0.5;
    public string Unit { get; set; } = string.Empty;
    public string Format { get; set; } = "0.#";

    public event EventHandler? ValueChanged;

    public double Value
    {
        get => _value;
        set
        {
            double v = Math.Clamp(Math.Round(value / Step) * Step, Minimum, Maximum);
            if (Math.Abs(v - _value) < 1e-9) return;
            _value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public NumericStepper()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        Size = new Size(Theme.S(this, 132), Theme.S(this, 28));
        BackColor = Theme.Card;
        Font = Theme.FontLabel;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public void SetValueSilent(double value)
    {
        _value = Math.Clamp(Math.Round(value / Step) * Step, Minimum, Maximum);
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0203) m.Msg = 0x0201;
        base.WndProc(ref m);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int part = _minusRect.Contains(e.Location) ? 1 : (_plusRect.Contains(e.Location) ? 2 : 0);
        if (part != _hoverPart) { _hoverPart = part; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverPart = 0;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled) return;
        Focus();
        if (_minusRect.Contains(e.Location)) Value -= Step;
        else if (_plusRect.Contains(e.Location)) Value += Step;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!Enabled) return;
        Value += Math.Sign(e.Delta) * Step;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) { Value -= Step; e.Handled = true; }
        else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) { Value += Step; e.Handled = true; }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float w = Width - 2f, h = Height - 2f;
        var rect = new RectangleF(1f, 1f, w, h);
        Theme.FillRound(g, Enabled ? Theme.Input : Theme.Blend(Theme.Input, BackColor, 0.35f), rect, Theme.S(this, 8));
        Theme.DrawRound(g, Enabled ? Theme.Border : Theme.BorderSoft, 1f, rect, Theme.S(this, 8));

        float btnW = Theme.S(this, 28);
        _minusRect = new RectangleF(2, 2, btnW, h - 2);
        _plusRect = new RectangleF(Width - btnW - 2, 2, btnW, h - 2);
        Color fg = Enabled ? Theme.Text : Theme.TextDim;

        if (_hoverPart == 1 && Enabled) Theme.FillRound(g, Theme.CardHover, _minusRect, Theme.S(this, 7));
        if (_hoverPart == 2 && Enabled) Theme.FillRound(g, Theme.CardHover, _plusRect, Theme.S(this, 7));

        using (var pen = new Pen(fg, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float cy = Height / 2f, cxL = _minusRect.X + _minusRect.Width / 2f, cxR = _plusRect.X + _plusRect.Width / 2f;
            float arm = Theme.F(this, 4f);
            g.DrawLine(pen, cxL - arm, cy, cxL + arm, cy);
            g.DrawLine(pen, cxR - arm, cy, cxR + arm, cy);
            g.DrawLine(pen, cxR, cy - arm, cxR, cy + arm);
        }

        string text = _value.ToString(Format) + (string.IsNullOrEmpty(Unit) ? "" : " " + Unit);
        var textRect = new Rectangle((int)(_minusRect.Right + 2), 0, Math.Max(10, (int)(_plusRect.Left - _minusRect.Right - 4)), Height);
        TextRenderer.DrawText(g, text, Font, textRect, fg, Theme.CenterCenter);

        if (Focused && ShowFocusCues && Enabled)
            Theme.DrawRound(g, Theme.Accent, 1.3f, new RectangleF(2, 2, Width - 4, Height - 4), Theme.S(this, 7));
    }
}
