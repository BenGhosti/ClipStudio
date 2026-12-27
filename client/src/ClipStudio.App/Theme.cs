using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ClipStudio.App;

internal enum AppIcon
{
    Mic,
    Chat,
    Speaker,
    Save,
    Play,
    Stop,
    Record,
    Folder,
    External,
    Scissors,
    Check,
    Waveform,
    Note,
    Refresh,
    ChevronDown,
    Clock,
    Pencil,
    MusicNote,
    MusicNoteOff,
    Trash,
    Tag
}

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(10, 14, 20);
    public static readonly Color BgSoft = Color.FromArgb(13, 18, 26);
    public static readonly Color Card = Color.FromArgb(18, 25, 35);
    public static readonly Color CardAlt = Color.FromArgb(23, 32, 45);
    public static readonly Color CardHover = Color.FromArgb(28, 39, 55);
    public static readonly Color Input = Color.FromArgb(11, 17, 25);
    public static readonly Color WaveBg = Color.FromArgb(10, 15, 22);
    public static readonly Color Border = Color.FromArgb(34, 46, 63);
    public static readonly Color BorderSoft = Color.FromArgb(26, 36, 50);

    public static readonly Color Text = Color.FromArgb(238, 243, 250);
    public static readonly Color TextMuted = Color.FromArgb(140, 155, 177);
    public static readonly Color TextDim = Color.FromArgb(95, 110, 132);

    public static readonly Color Accent = Color.FromArgb(45, 212, 191);
    public static readonly Color AccentHover = Color.FromArgb(78, 226, 207);
    public static readonly Color AccentPressed = Color.FromArgb(32, 184, 166);
    public static readonly Color OnAccent = Color.FromArgb(5, 31, 29);

    public static readonly Color Red = Color.FromArgb(244, 63, 94);
    public static readonly Color RedHover = Color.FromArgb(255, 88, 114);
    public static readonly Color RedPressed = Color.FromArgb(214, 45, 76);

    public static readonly Color Amber = Color.FromArgb(251, 191, 36);
    public static readonly Color Blue = Color.FromArgb(96, 165, 250);
    public static readonly Color Purple = Color.FromArgb(168, 140, 250);
    public static readonly Color Green = Color.FromArgb(52, 211, 153);

    public static readonly Color[] TrackColors = [Blue, Purple, Color.FromArgb(30, 215, 96), Amber];

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    /// <summary>Uses the dark Explorer scrollbars for multiline TextBoxes/log boxes on Windows 10/11.</summary>
    public static void ApplyDarkScrollbars(Control control)
    {
        void Apply(object? s, EventArgs e)
        {
            try { if (control.IsHandleCreated) SetWindowTheme(control.Handle, "DarkMode_Explorer", null); } catch { /* ignore */ }
        }
        control.HandleCreated += Apply;
        if (control.IsHandleCreated) Apply(control, EventArgs.Empty);
    }

    public static readonly Color ButtonText = Text;

    public static readonly string FontFamilyRegular = "Segoe UI";
    public static readonly string FontFamilySemibold = ResolveFamily("Segoe UI Semibold", "Segoe UI");
    public static readonly string FontFamilyBold = ResolveFamily("Segoe UI", "Segoe UI");

    public static readonly Font FontBase = new(FontFamilyRegular, 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontSmall = new(FontFamilyRegular, 8.25f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontTiny = new(FontFamilyRegular, 7.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontLabel = new(FontFamilySemibold, 8f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontTitle = new(FontFamilySemibold, 10.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontSection = new(FontFamilySemibold, 8.25f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontButton = new(FontFamilySemibold, 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontButtonSmall = new(FontFamilySemibold, 8.25f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontBig = new(FontFamilySemibold, 17f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontTimer = new(FontFamilySemibold, 35f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font FontPill = new(FontFamilySemibold, 8.5f, FontStyle.Regular, GraphicsUnit.Point);

    public const TextFormatFlags LeftCenter =
        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

    public const TextFormatFlags RightCenter =
        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

    public const TextFormatFlags CenterCenter =
        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    public const TextFormatFlags CenterEllipsis =
        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

    private static string ResolveFamily(string preferred, string fallback)
    {
        try
        {
            using var installed = new InstalledFontCollection();
            foreach (var f in installed.Families)
            {
                if (string.Equals(f.Name, preferred, StringComparison.OrdinalIgnoreCase)) return preferred;
            }
        }
        catch
        {
            // ignorieren
        }
        return fallback;
    }

    public static int S(Control control, float px)
    {
        return (int)Math.Round(px * control.DeviceDpi / 96f);
    }

    public static float F(Control control, float px)
    {
        return px * control.DeviceDpi / 96f;
    }

    public static Color Blend(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(a.A + (b.A - a.A) * t),
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static Color Alpha(Color c, int alpha)
    {
        return Color.FromArgb(Math.Clamp(alpha, 0, 255), c.R, c.G, c.B);
    }

    public static GraphicsPath RoundRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float w = rect.Width, h = rect.Height;
        if (w <= 0 || h <= 0)
        {
            path.AddRectangle(rect);
            return path;
        }
        float d = Math.Min(radius * 2f, Math.Min(w, h));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics g, Color color, RectangleF rect, float radius)
    {
        using var path = RoundRect(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void DrawRound(Graphics g, Color color, float width, RectangleF rect, float radius)
    {
        using var path = RoundRect(rect, radius);
        using var pen = new Pen(color, width) { Alignment = PenAlignment.Center };
        g.DrawPath(pen, path);
    }

    public static Size Measure(string text, Font font)
    {
        return TextRenderer.MeasureText(text, font, new Size(10000, 4000), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    public static void DrawLogo(Graphics g, RectangleF rect)
    {
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundRect(rect, rect.Width * 0.27f))
        using (var brush = new LinearGradientBrush(rect, Color.FromArgb(38, 220, 198), Color.FromArgb(79, 124, 255), 45f))
        {
            g.FillPath(brush, path);
        }
        float[] heights = [0.30f, 0.52f, 0.78f, 0.48f, 0.28f];
        float barW = rect.Width * 0.095f;
        float gap = rect.Width * 0.062f;
        float totalW = heights.Length * barW + (heights.Length - 1) * gap;
        float startX = rect.X + (rect.Width - totalW) / 2f;
        float centerY = rect.Y + rect.Height / 2f;
        using var white = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
        for (int i = 0; i < heights.Length; i++)
        {
            float h = rect.Height * 0.56f * heights[i];
            var bar = new RectangleF(startX + i * (barW + gap), centerY - h / 2f, barW, h);
            FillRound(g, white.Color, bar, Math.Min(barW, h) * 0.4f);
        }
        g.SmoothingMode = oldSmoothing;
    }

    public static void DrawIcon(Graphics g, AppIcon icon, RectangleF r, Color color)
    {
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float U(float t) => t * Math.Min(r.Width, r.Height);
        float X(float t) => r.X + t * r.Width;
        float Y(float t) => r.Y + t * r.Height;
        float stroke = Math.Max(1.35f, U(0.095f));
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var brush = new SolidBrush(color);

        switch (icon)
        {
            case AppIcon.Mic:
            {
                FillRound(g, color, new RectangleF(X(0.36f), Y(0.08f), U(0.28f), U(0.46f)), U(0.14f));
                g.DrawArc(pen, X(0.22f), Y(0.26f), U(0.56f), U(0.54f), 0, 180);
                g.DrawLine(pen, X(0.5f), Y(0.80f), X(0.5f), Y(0.92f));
                g.DrawLine(pen, X(0.34f), Y(0.93f), X(0.66f), Y(0.93f));
                break;
            }
            case AppIcon.Chat:
            {
                using var bubble = RoundRect(new RectangleF(X(0.12f), Y(0.14f), U(0.76f), U(0.56f)), U(0.17f));
                g.DrawPath(pen, bubble);
                g.DrawLines(pen, [new PointF(X(0.30f), Y(0.70f)), new PointF(X(0.22f), Y(0.89f)), new PointF(X(0.46f), Y(0.70f))]);
                g.FillEllipse(brush, X(0.31f), Y(0.38f), U(0.075f), U(0.075f));
                g.FillEllipse(brush, X(0.46f), Y(0.38f), U(0.075f), U(0.075f));
                g.FillEllipse(brush, X(0.61f), Y(0.38f), U(0.075f), U(0.075f));
                break;
            }
            case AppIcon.Speaker:
            {
                var body = new PointF[]
                {
                    new(X(0.10f), Y(0.38f)), new(X(0.28f), Y(0.38f)), new(X(0.50f), Y(0.18f)),
                    new(X(0.50f), Y(0.82f)), new(X(0.28f), Y(0.62f)), new(X(0.10f), Y(0.62f))
                };
                using (var bodyPen = new Pen(color, stroke * 0.9f) { LineJoin = LineJoin.Round })
                {
                    g.DrawPolygon(bodyPen, body);
                }
                g.DrawArc(pen, X(0.42f), Y(0.30f), U(0.42f), U(0.40f), -52, 104);
                g.DrawArc(pen, X(0.36f), Y(0.16f), U(0.64f), U(0.68f), -52, 104);
                break;
            }
            case AppIcon.Save:
            {
                g.DrawLine(pen, X(0.5f), Y(0.12f), X(0.5f), Y(0.64f));
                g.DrawLines(pen, [new PointF(X(0.32f), Y(0.47f)), new PointF(X(0.5f), Y(0.65f)), new PointF(X(0.68f), Y(0.47f))]);
                g.DrawLines(pen, [new PointF(X(0.16f), Y(0.68f)), new PointF(X(0.16f), Y(0.86f)), new PointF(X(0.84f), Y(0.86f)), new PointF(X(0.84f), Y(0.68f))]);
                break;
            }
            case AppIcon.Play:
            {
                var pts = new PointF[] { new(X(0.31f), Y(0.16f)), new(X(0.84f), Y(0.5f)), new(X(0.31f), Y(0.84f)) };
                using var playPen = new Pen(color, stroke * 1.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawPolygon(playPen, pts);
                using var fill = new SolidBrush(color);
                g.FillPolygon(fill, pts);
                break;
            }
            case AppIcon.Stop:
            {
                FillRound(g, color, new RectangleF(X(0.22f), Y(0.22f), U(0.56f), U(0.56f)), U(0.11f));
                break;
            }
            case AppIcon.Record:
            {
                g.FillEllipse(brush, X(0.23f), Y(0.23f), U(0.54f), U(0.54f));
                break;
            }
            case AppIcon.Folder:
            {
                var pts = new PointF[]
                {
                    new(X(0.10f), Y(0.82f)), new(X(0.10f), Y(0.28f)), new(X(0.38f), Y(0.28f)),
                    new(X(0.46f), Y(0.38f)), new(X(0.90f), Y(0.38f)), new(X(0.90f), Y(0.82f))
                };
                g.DrawPolygon(pen, pts);
                break;
            }
            case AppIcon.External:
            {
                g.DrawLine(pen, X(0.42f), Y(0.58f), X(0.82f), Y(0.18f));
                g.DrawLines(pen, [new PointF(X(0.54f), Y(0.18f)), new PointF(X(0.82f), Y(0.18f)), new PointF(X(0.82f), Y(0.46f))]);
                g.DrawLines(pen, [new PointF(X(0.56f), Y(0.24f)), new PointF(X(0.24f), Y(0.24f)), new PointF(X(0.24f), Y(0.80f)), new PointF(X(0.80f), Y(0.80f)), new PointF(X(0.80f), Y(0.48f))]);
                break;
            }
            case AppIcon.Scissors:
            {
                float cr = U(0.15f);
                g.DrawEllipse(pen, X(0.12f), Y(0.16f), cr, cr);
                g.DrawEllipse(pen, X(0.12f), Y(0.68f), cr, cr);
                g.DrawLine(pen, X(0.29f), Y(0.30f), X(0.86f), Y(0.76f));
                g.DrawLine(pen, X(0.29f), Y(0.70f), X(0.86f), Y(0.24f));
                g.DrawLine(pen, X(0.43f), Y(0.51f), X(0.86f), Y(0.76f));
                break;
            }
            case AppIcon.Check:
            {
                g.DrawLines(pen, [new PointF(X(0.16f), Y(0.53f)), new PointF(X(0.41f), Y(0.77f)), new PointF(X(0.85f), Y(0.23f))]);
                break;
            }
            case AppIcon.Waveform:
            {
                float[] heights = [0.34f, 0.64f, 0.88f, 0.54f, 0.30f];
                float bw = 0.10f;
                for (int i = 0; i < heights.Length; i++)
                {
                    float cx = 0.18f + i * 0.16f;
                    float h = heights[i] * 0.86f;
                    var bar = new RectangleF(X(cx), Y(0.5f - h / 2f), U(bw), U(h));
                    FillRound(g, color, bar, U(bw * 0.45f));
                }
                break;
            }
            case AppIcon.Note:
            {
                g.DrawLine(pen, X(0.60f), Y(0.78f), X(0.60f), Y(0.16f));
                g.DrawLines(pen, [new PointF(X(0.60f), Y(0.16f)), new PointF(X(0.84f), Y(0.24f))]);
                g.FillEllipse(brush, X(0.26f), Y(0.62f), U(0.38f), U(0.28f));
                break;
            }
            case AppIcon.MusicNote:
            {
                g.DrawLine(pen, X(0.60f), Y(0.78f), X(0.60f), Y(0.16f));
                g.DrawLines(pen, [new PointF(X(0.60f), Y(0.16f)), new PointF(X(0.84f), Y(0.24f))]);
                g.FillEllipse(brush, X(0.26f), Y(0.62f), U(0.38f), U(0.28f));
                break;
            }
            case AppIcon.Trash:
            {
                // Mülleimer: Deckel, Henkel, Korpus mit zwei Streben
                g.DrawLine(pen, X(0.14f), Y(0.27f), X(0.86f), Y(0.27f));
                g.DrawLines(pen, [new PointF(X(0.38f), Y(0.27f)), new PointF(X(0.40f), Y(0.13f)), new PointF(X(0.60f), Y(0.13f)), new PointF(X(0.62f), Y(0.27f))]);
                g.DrawLines(pen, [new PointF(X(0.23f), Y(0.27f)), new PointF(X(0.28f), Y(0.88f)), new PointF(X(0.72f), Y(0.88f)), new PointF(X(0.77f), Y(0.27f))]);
                g.DrawLine(pen, X(0.42f), Y(0.40f), X(0.42f), Y(0.74f));
                g.DrawLine(pen, X(0.58f), Y(0.40f), X(0.58f), Y(0.74f));
                break;
            }
            case AppIcon.MusicNoteOff:
            {
                // Durchgestrichene Musiknote = Vorschau-Ton aus
                g.DrawLine(pen, X(0.60f), Y(0.78f), X(0.60f), Y(0.16f));
                g.DrawLines(pen, [new PointF(X(0.60f), Y(0.16f)), new PointF(X(0.84f), Y(0.24f))]);
                g.FillEllipse(brush, X(0.26f), Y(0.62f), U(0.38f), U(0.28f));
                using var slash = new Pen(color, stroke * 1.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(slash, X(0.12f), Y(0.12f), X(0.88f), Y(0.88f));
                break;
            }
            case AppIcon.Pencil:
            {
                // Stift (Diagonale von unten links nach oben rechts), gefüllt
                var pts = new PointF[]
                {
                    new(X(0.08f), Y(0.92f)), new(X(0.16f), Y(0.68f)), new(X(0.69f), Y(0.15f)),
                    new(X(0.85f), Y(0.31f)), new(X(0.32f), Y(0.84f))
                };
                g.FillPolygon(brush, pts);
                using var cut = new Pen(Theme.Card, Math.Max(1.2f, stroke * 0.75f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(cut, X(0.60f), Y(0.24f), X(0.76f), Y(0.40f));
                break;
            }
            case AppIcon.Refresh:
            {
                g.DrawArc(pen, X(0.18f), Y(0.18f), U(0.64f), U(0.64f), -40f, 280f);
                g.DrawLines(pen, [new PointF(X(0.70f), Y(0.10f)), new PointF(X(0.86f), Y(0.32f)), new PointF(X(0.60f), Y(0.34f))]);
                break;
            }
            case AppIcon.ChevronDown:
            {
                g.DrawLines(pen, [new PointF(X(0.22f), Y(0.38f)), new PointF(X(0.5f), Y(0.64f)), new PointF(X(0.78f), Y(0.38f))]);
                break;
            }
            case AppIcon.Clock:
            {
                g.DrawEllipse(pen, X(0.12f), Y(0.12f), U(0.76f), U(0.76f));
                g.DrawLines(pen, [new PointF(X(0.5f), Y(0.30f)), new PointF(X(0.5f), Y(0.52f)), new PointF(X(0.68f), Y(0.62f))]);
                break;
            }
            case AppIcon.Tag:
            {
                g.DrawLines(pen, [new PointF(X(0.12f), Y(0.14f)), new PointF(X(0.52f), Y(0.14f)), new PointF(X(0.88f), Y(0.50f)),
                    new PointF(X(0.50f), Y(0.88f)), new PointF(X(0.12f), Y(0.50f)), new PointF(X(0.12f), Y(0.14f))]);
                g.FillEllipse(brush, X(0.28f), Y(0.28f), U(0.13f), U(0.13f));
                break;
            }
        }

        g.SmoothingMode = oldSmoothing;
    }
}
