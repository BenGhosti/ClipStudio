using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// Library as a virtualized, smoothly scrolling card grid (like Medal): thumbnails from a RAM+disk cache,
/// hover preview, click opens the in-app viewer, footer icons for rename / preview-sound / show in Explorer.
/// Search, filters and sorting on top.
/// Cards are rendered once into cached bitmaps (background threads) and blitted natively while scrolling,
/// so scrolling only repaints one double-buffered surface and stays smooth even on software-rendered desktops.
/// </summary>
internal sealed class LibraryPage : Panel
{
    private const int ThumbCacheLimit = 320;

    private enum CardAction { None, Rename, Organize, PreviewSound, Folder }

    /// <summary>Model for one card (no window handle – the grid draws cached bitmaps for it).</summary>
    private sealed class ClipCard
    {
        public LibraryClip Clip { get; }
        public int Index { get; }
        public Control? Owner { get; set; }
        public Image? ThumbnailImage { get; set; }
        public bool HasThumbRequest { get; set; }
        public Rectangle Bounds { get; set; }
        public int Version;
        public GdiBitmap? Render;
        public int RenderVersion = -1;
        public bool RenderQueued;

        public ClipCard(LibraryClip clip, int index)
        {
            Clip = clip;
            Index = index;
        }

        public static int HeightForWidth(Control s, int width)
        {
            int imgW = Math.Max(20, width - Theme.S(s, 12));
            int imgH = (int)Math.Round(imgW * 9.0 / 16.0);
            return Theme.S(s, 6) + imgH + Theme.S(s, 8) + Theme.S(s, 22) + Theme.S(s, 2) + Theme.S(s, 17) + Theme.S(s, 17) + Theme.S(s, 8) + Theme.S(s, 28) + Theme.S(s, 8);
        }

        public static int ListHeightFor(Control s) => Theme.S(s, 86);

        public static Rectangle ImageRectIn(Control s, Rectangle b, bool listMode = false)
        {
            int pad = Theme.S(s, 6);
            if (listMode)
            {
                int lh = Math.Max(20, b.Height - pad * 2);
                int lw = LnThumbWidth(b.Width, lh);
                return new Rectangle(b.X + pad, b.Y + pad, lw, lh);
            }
            int w = Math.Max(20, b.Width - pad * 2);
            int h = (int)Math.Round(w * 9.0 / 16.0);
            return new Rectangle(b.X + pad, b.Y + pad, w, h);
        }

        public static int LnThumbWidth(int cardW, int imgH) =>
            Math.Min(Math.Max(20, cardW / 4), (int)Math.Round(Math.Max(20, imgH) * 16.0 / 9.0));

        public static Rectangle FooterButtonRectRaw(int cardW, int cardH, float scale, CardAction action, bool listMode = false)
        {
            int S(float px) => (int)Math.Round(px * scale);
            int b = S(28), gap = S(2), pad = S(6);
            int y = listMode ? (cardH - b) / 2 : cardH - S(8) - b - S(5);
            int folderX = cardW - pad - b;
            int previewX = folderX - b - gap;
            int organizeX = previewX - b - gap;
            int renameX = organizeX - b - gap;
            int x = action switch { CardAction.Rename => renameX, CardAction.Organize => organizeX, CardAction.PreviewSound => previewX, _ => folderX };
            return new Rectangle(x, y, b, b);
        }

        public static Rectangle FooterButtonRect(Control s, int cardW, int cardH, CardAction action, bool listMode = false) =>
            FooterButtonRectRaw(cardW, cardH, s.DeviceDpi / 96f, action, listMode);

        public CardAction HitAction(Point local)
        {
            if (Owner is not SmoothClipGrid g) return CardAction.None;
            foreach (var a in new[] { CardAction.Rename, CardAction.Organize, CardAction.PreviewSound, CardAction.Folder })
                if (g.FooterRect(Bounds.Width, Bounds.Height, a).Contains(local)) return a;
            return CardAction.None;
        }
    }

    /// <summary>Immutable snapshot of everything needed to render one card bitmap off the UI thread.</summary>
    private sealed class CardVisual
    {
        public int Version;
        public int Width, Height;
        public float Scale;
        public Image? Thumbnail;
        public string Title = string.Empty, Meta1 = string.Empty, Meta2 = string.Empty, DurationText = string.Empty;
        public bool Untitled, HasVideo;
        public Color SourceColor, PlaceholderColor;
        public AppIcon PreviewIcon = AppIcon.MusicNoteOff;
        public Color PreviewColor = Theme.TextDim;
        public bool ListMode;
        public bool HasCategory, IsHidden;
        public string CategoryText = string.Empty, TagsText = string.Empty;
        public List<(string Text, Color Color)> Badges = [];
        // The memory bitmap HDC already renders fonts at the system DPI - fonts must NOT be scaled a second time.
        public Font FontTiny = Theme.FontTiny, FontButton = Theme.FontButton;

        public static CardVisual Create(Control owner, ClipCard card, int width, int height, bool previewSoundOn, bool listMode = false)
        {
            var clip = card.Clip;
            float scale = owner.DeviceDpi / 96f;
            var v = new CardVisual
            {
                Version = card.Version,
                Width = width,
                Height = height,
                Scale = scale,
                ListMode = listMode,
                Thumbnail = card.ThumbnailImage,
                HasVideo = clip.VideoTracks > 0,
                Untitled = ClipTitles.IsUntitled(clip),
                SourceColor = clip.Source switch { "medal" => Theme.Purple, "external" => Theme.Blue, _ => Theme.Accent },
                PlaceholderColor = clip.VideoTracks > 0 ? Theme.Alpha(Theme.Accent, 120) : Theme.Alpha(Theme.TextMuted, 110),
                HasCategory = !string.IsNullOrWhiteSpace(clip.Category),
                CategoryText = clip.Category ?? string.Empty,
                TagsText = clip.Tags ?? string.Empty,
                IsHidden = clip.Hidden,
                PreviewIcon = previewSoundOn ? AppIcon.MusicNote : AppIcon.MusicNoteOff,
                PreviewColor = previewSoundOn ? Theme.Accent : Theme.TextDim,
                DurationText = CompactDuration(clip.DurationSeconds)
            };
            string title = ClipTitles.DisplayTitle(clip);
            if (v.Untitled && ClipTitles.SplitMonitors(clip.Monitors).Length > 0) title += "  ·  " + ClipTitles.AutoTitle(clip.Monitors);
            v.Title = title;
            v.Meta1 = clip.SourceLabel + "  ·  " + UiFormat.ClipTitle(clip.RecordedAtLocal);
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(clip.ResolutionLabel)) parts.Add(clip.ResolutionLabel);
            parts.Add(UiFormat.DurationShort(clip.DurationSeconds));
            parts.Add(UiFormat.FileSize(clip.SizeBytes));
            if (v.HasCategory) parts.Insert(0, clip.Category);
            if (!string.IsNullOrWhiteSpace(clip.Tags)) parts.Add("#" + string.Join(" #", ClipOrganization.SplitTags(clip.Tags).Take(2)));
            v.Meta2 = string.Join(" · ", parts);
            if (clip.Hidden) v.Badges.Add(("Hidden", Theme.Amber));

            // Presence badges
            if (clip.IsCloudOnly)
            {
                v.Badges.Add(("Cloud only", Theme.Purple));
                if (clip.PendingUpload) v.Badges.Add((clip.PendingState ?? "Uploading…", Theme.Amber));
            }
            else
            {
                bool renaming = !string.IsNullOrEmpty(clip.PendingState) && clip.PendingState.StartsWith("Renaming", StringComparison.OrdinalIgnoreCase);
                if (clip.IsCloud)
                {
                    v.Badges.Add(("This PC", Theme.Accent));
                    v.Badges.Add(("Cloud", Theme.Purple));
                }
                else if (clip.CloudTombstone)
                {
                    v.Badges.Add(("This PC", Theme.Accent));
                    v.Badges.Add(("Removed from cloud", Theme.Red));
                }
                else if (clip.PendingUpload || renaming)
                {
                    v.Badges.Add(("This PC", Theme.Accent));
                }
                else
                {
                    v.Badges.Add(("Only on this PC", Theme.TextMuted));
                }
                if (clip.PendingUpload) v.Badges.Add((clip.PendingState ?? "Uploading…", Theme.Amber));
            }
            if (!clip.PendingUpload && !string.IsNullOrEmpty(clip.PendingState) && clip.PendingState.StartsWith("Renaming", StringComparison.OrdinalIgnoreCase))
                v.Badges.Add((clip.PendingState, Theme.Amber));
            return v;
        }

        /// <summary>Renders the full card (opaque, corners filled with the page background) into a 32bpp bitmap.</summary>
        public static Bitmap Render(CardVisual v)
        {
            if (v.ListMode) return RenderList(v);
            var bmp = new Bitmap(v.Width, v.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            float sc = v.Scale;
            int S(float px) => (int)Math.Round(px * sc);
            float F(float px) => px * sc;

            var cardRect = new RectangleF(0.5f, 0.5f, v.Width - 1f, v.Height - 1f);
            using (var path = Theme.RoundRect(cardRect, F(14)))
            {
                using var fill = new SolidBrush(Theme.Card);
                g.FillPath(fill, path);
                using var pen = new Pen(Theme.Border, 1f);
                g.DrawPath(pen, path);
            }

            int pad = S(6);
            int imgW = Math.Max(20, v.Width - pad * 2);
            int imgH = (int)Math.Round(imgW * 9.0 / 16.0);
            var img = new Rectangle(pad, pad, imgW, imgH);
            var imgF = new RectangleF(img.X, img.Y, img.Width, img.Height);
            using (var clipPath = Theme.RoundRect(imgF, F(10)))
            {
                var state = g.Save();
                g.SetClip(clipPath, CombineMode.Intersect);
                if (v.Thumbnail != null)
                {
                    try
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        lock (v.Thumbnail) g.DrawImage(v.Thumbnail, imgF);
                        float veilH = img.Height * 0.28f;
                        using var veil = new LinearGradientBrush(new RectangleF(img.X, img.Bottom - veilH, img.Width, veilH), Color.Transparent, Color.FromArgb(110, 0, 0, 0), LinearGradientMode.Vertical);
                        g.FillRectangle(veil, img.X, img.Bottom - veilH, img.Width, veilH);
                    }
                    catch { /* image unavailable – keep placeholder background */ }
                }
                else
                {
                    using var bg = new SolidBrush(Theme.WaveBg);
                    g.FillRectangle(bg, imgF);
                    float ic = F(26f);
                    Theme.DrawIcon(g, v.HasVideo ? AppIcon.Waveform : AppIcon.MusicNote, new RectangleF(img.X + (img.Width - ic) / 2f, img.Y + (img.Height - ic) / 2f, ic, ic), v.PlaceholderColor);
                }
                g.Restore(state);
            }

            // Presence badges (top-left of the preview) and duration badge (bottom-right)
            int x = img.X + S(6), y = img.Y + S(6), maxX = img.Right - S(6);
            foreach (var (text, color) in v.Badges)
            {
                var size = TextRenderer.MeasureText(text, v.FontTiny, new Size(2000, 80), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int w = size.Width + S(18), h = S(17);
                if (x + w > maxX) break;
                var rect = new RectangleF(x, y, w, h);
                Theme.FillRound(g, Color.FromArgb(190, 5, 8, 12), rect, F(6));
                float dot = F(4.5f);
                using (var db = new SolidBrush(color)) g.FillEllipse(db, x + S(5), y + (h - dot) / 2f, dot, dot);
                TextRenderer.DrawText(g, text, v.FontTiny, new Rectangle(x + S(12), y, w - S(12), h), color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                x += w + S(4);
            }
            var ts = TextRenderer.MeasureText(v.DurationText, v.FontTiny, new Size(2000, 80), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            int bw = ts.Width + S(14), bh = S(19);
            var badge = new RectangleF(img.Right - S(8) - bw, img.Bottom - S(8) - bh, bw, bh);
            Theme.FillRound(g, Color.FromArgb(175, 5, 8, 12), badge, F(6));
            TextRenderer.DrawText(g, v.DurationText, v.FontTiny, Rectangle.Round(badge), Color.White, Theme.CenterCenter);

            // Title + metadata
            int tx = S(12), tw = Math.Max(20, v.Width - S(24));
            y = img.Bottom + S(8);
            TextRenderer.DrawText(g, v.Title, v.FontButton, new Rectangle(tx, y, tw, S(22)), v.Untitled ? Theme.TextMuted : Theme.Text, Theme.LeftCenter);
            y += S(22) + S(2);
            float dotSz = F(5f);
            using (var db = new SolidBrush(v.SourceColor)) g.FillEllipse(db, tx, y + (S(17) - dotSz) / 2f, dotSz, dotSz);
            TextRenderer.DrawText(g, v.Meta1, v.FontTiny, new Rectangle(tx + S(11), y, tw - S(11), S(17)), Theme.TextMuted, Theme.LeftCenter);
            y += S(17);
            TextRenderer.DrawText(g, v.Meta2, v.FontTiny, new Rectangle(tx, y, tw, S(17)), Theme.TextDim, Theme.LeftCenter);

            // Footer icons: rename, preview-sound mute toggle, show in folder (hover highlight / hint are drawn as overlay)
            foreach (var action in new[] { CardAction.Rename, CardAction.Organize, CardAction.PreviewSound, CardAction.Folder })
            {
                var r = ClipCard.FooterButtonRectRaw(v.Width, v.Height, sc, action);
                var icon = action switch { CardAction.Rename => AppIcon.Pencil, CardAction.Organize => AppIcon.Tag, CardAction.PreviewSound => v.PreviewIcon, _ => AppIcon.Folder };
                Color col = action == CardAction.PreviewSound ? v.PreviewColor : Theme.TextDim;
                float ic = F(14);
                Theme.DrawIcon(g, icon, new RectangleF(r.X + (r.Width - ic) / 2f, r.Y + (r.Height - ic) / 2f, ic, ic), col);
            }
            return bmp;
        }

        /// <summary>Compact list row: thumbnail left, title + metadata, footer icons on the right.</summary>
        private static Bitmap RenderList(CardVisual v)
        {
            var bmp = new Bitmap(v.Width, v.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            float sc = v.Scale;
            int S(float px) => (int)Math.Round(px * sc);
            float F(float px) => px * sc;

            var cardRect = new RectangleF(0.5f, 0.5f, v.Width - 1f, v.Height - 1f);
            using (var path = Theme.RoundRect(cardRect, F(12)))
            {
                using var fill = new SolidBrush(Theme.Card);
                g.FillPath(fill, path);
                using var pen = new Pen(Theme.Border, 1f);
                g.DrawPath(pen, path);
            }

            int pad = S(8);
            int imgH = Math.Max(20, v.Height - pad * 2);
            int imgW = ClipCard.LnThumbWidth(v.Width, imgH);
            var img = new Rectangle(pad, pad, imgW, imgH);
            var imgF = new RectangleF(img.X, img.Y, img.Width, img.Height);
            using (var clipPath = Theme.RoundRect(imgF, F(8)))
            {
                var state = g.Save();
                g.SetClip(clipPath, CombineMode.Intersect);
                if (v.Thumbnail != null)
                {
                    try
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        lock (v.Thumbnail) g.DrawImage(v.Thumbnail, imgF);
                    }
                    catch { /* image unavailable - keep placeholder background */ }
                }
                else
                {
                    using var bg = new SolidBrush(Theme.WaveBg);
                    g.FillRectangle(bg, imgF);
                    float ic = F(20f);
                    Theme.DrawIcon(g, v.HasVideo ? AppIcon.Waveform : AppIcon.MusicNote, new RectangleF(img.X + (img.Width - ic) / 2f, img.Y + (img.Height - ic) / 2f, ic, ic), v.PlaceholderColor);
                }
                g.Restore(state);
            }

            // Duration badge on the thumbnail
            var ts = TextRenderer.MeasureText(v.DurationText, v.FontTiny, new Size(2000, 80), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            int bw = ts.Width + S(12), bh = S(18);
            var badge = new RectangleF(img.Right - S(6) - bw, img.Bottom - S(6) - bh, bw, bh);
            Theme.FillRound(g, Color.FromArgb(175, 5, 8, 12), badge, F(5));
            TextRenderer.DrawText(g, v.DurationText, v.FontTiny, Rectangle.Round(badge), Color.White, Theme.CenterCenter);

            var renameRect = ClipCard.FooterButtonRectRaw(v.Width, v.Height, sc, CardAction.Rename, listMode: true);
            int tx = img.Right + S(12), tw = Math.Max(20, renameRect.X - S(10) - tx);
            int ty = S(8);
            TextRenderer.DrawText(g, v.Title, v.FontButton, new Rectangle(tx, ty, tw, S(22)), v.Untitled ? Theme.TextMuted : Theme.Text, Theme.LeftCenter);
            ty += S(24);
            float dotSz = F(5f);
            using (var db = new SolidBrush(v.SourceColor)) g.FillEllipse(db, tx, ty + (S(16) - dotSz) / 2f, dotSz, dotSz);
            TextRenderer.DrawText(g, v.Meta1, v.FontTiny, new Rectangle(tx + S(11), ty, tw - S(11), S(16)), Theme.TextMuted, Theme.LeftCenter);
            ty += S(18);
            string meta = v.Meta2;
            if (v.Badges.Count > 0) meta += "  ·  " + string.Join("  ·  ", v.Badges.Select(b => b.Text));
            TextRenderer.DrawText(g, meta, v.FontTiny, new Rectangle(tx, ty, tw, S(16)), Theme.TextDim, Theme.LeftCenter);

            foreach (var action in new[] { CardAction.Rename, CardAction.Organize, CardAction.PreviewSound, CardAction.Folder })
            {
                var r = ClipCard.FooterButtonRectRaw(v.Width, v.Height, sc, action, listMode: true);
                var icon = action switch { CardAction.Rename => AppIcon.Pencil, CardAction.Organize => AppIcon.Tag, CardAction.PreviewSound => v.PreviewIcon, _ => AppIcon.Folder };
                Color col = action == CardAction.PreviewSound ? v.PreviewColor : Theme.TextDim;
                float ic = F(14);
                Theme.DrawIcon(g, icon, new RectangleF(r.X + (r.Width - ic) / 2f, r.Y + (r.Height - ic) / 2f, ic, ic), col);
            }
            return bmp;
        }

        private static string CompactDuration(double seconds)
        {
            long t = Math.Max(0, (long)Math.Round(seconds));
            return t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60}:{t % 60:00}";
        }
    }

    /// <summary>
    /// Virtualized, smoothly scrolling card grid. Only visible cards (plus one row of buffer) have models.
    /// Each card is rendered off the UI thread into a cached bitmap and blitted with native GDI, so scrolling
    /// does not run any GDI+ path/scaling work per frame. The slim vertical scrollbar is drawn by the grid itself;
    /// there is no horizontal scrollbar. Scrolling is animated (wheel, scrollbar drag, keyboard).
    /// </summary>
    private sealed class SmoothClipGrid : Panel
    {
        private readonly Func<int, ClipCard> _createCard;
        private readonly Dictionary<int, ClipCard> _cards = new();
        private readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
        private readonly VideoSurface _surface;
        private readonly SemaphoreSlim _renderSlots = new(2);
        private readonly HashSet<CardVisual> _inFlight = new();
        private int _itemCount;
        private int _columns = 1, _cardWidth = 200, _cardHeight = 200, _gap = 14, _contentHeight;
        private double _scroll, _target;
        private int _firstIdx = -1, _lastIdx = -1;
        private bool _dragging, _thumbHover, _scrollActive;
        private int _dragOffset;
        private Rectangle _trackRect = Rectangle.Empty, _thumbRect = Rectangle.Empty;
        private int _hoverIndex = -1;
        private CardAction _hoverAction = CardAction.None;
        private int _pressIndex = -1;
        private CardAction _pressAction = CardAction.None;
        private int _previewIndex = -1;
        private GdiBitmap? _cardBg;
        private readonly TextBox _renameBox;
        private int _renameIndex = -1;
        private string _renameOriginal = string.Empty;
        private bool _renameClosing;
        private readonly HashSet<int> _selected = [];
        private int _selectionAnchor = -1;
        public bool SelectionMode { get; private set; }
        public IReadOnlyCollection<int> SelectedIndices => _selected;
        public event Action? SelectionChanged;

        public event Action? ViewportChanged;
        public event Action? ScrollStarted;
        public event Action? ScrollEnded;
        public event Action<int>? CardOpenRequested;
        public event Action<int, CardAction>? CardActionRequested;
        public event Action<int, string>? RenameCommitted;
        public event Action<int>? HoverStart;
        public event Action<int>? HoverEnd;

        public IEnumerable<ClipCard> Cards => _cards.Values;
        public double ScrollOffset => _scroll;
        public bool IsScrolling => _dragging || _anim.Enabled;
        /// <summary>Whether hover previews currently play audio (drives the music-note icon on every card).</summary>
        public bool PreviewSoundOn { get; set; }
        /// <summary>False = card grid, true = compact single-column list.</summary>
        public bool ListMode { get; private set; }
        private int _cardSize = 1;

        public Rectangle FooterRect(int cardW, int cardH, CardAction action) =>
            ClipCard.FooterButtonRectRaw(cardW, cardH, DeviceDpi / 96f, action, ListMode);

        public void SetSelectionMode(bool on)
        {
            if (SelectionMode == on) return;
            SelectionMode = on;
            _selected.Clear();
            _selectionAnchor = -1;
            Invalidate();
            SelectionChanged?.Invoke();
        }

        public void ClearSelection()
        {
            if (_selected.Count == 0 && _selectionAnchor < 0) return;
            _selected.Clear();
            _selectionAnchor = -1;
            Invalidate();
            SelectionChanged?.Invoke();
        }

        public void SelectAll()
        {
            _selected.Clear();
            for (int i = 0; i < _itemCount; i++) _selected.Add(i);
            _selectionAnchor = 0;
            Invalidate();
            SelectionChanged?.Invoke();
        }

        private void ToggleSelect(int index, bool ctrl, bool shift)
        {
            if (index < 0 || index >= _itemCount) return;
            if (shift && _selectionAnchor >= 0)
            {
                if (!ctrl) _selected.Clear();
                int a = Math.Min(_selectionAnchor, index), b = Math.Max(_selectionAnchor, index);
                for (int i = a; i <= b; i++) _selected.Add(i);
            }
            else if (ctrl)
            {
                if (!_selected.Remove(index)) _selected.Add(index);
                _selectionAnchor = index;
            }
            else
            {
                bool wasOnly = _selected.Count == 1 && _selected.Contains(index);
                _selected.Clear();
                if (!wasOnly || shift) _selected.Add(index);
                _selectionAnchor = index;
            }
            Invalidate();
            SelectionChanged?.Invoke();
        }

        /// <summary>Switches between grid and list layout and changes the grid card size (0 small, 1 medium, 2 large).</summary>
        public void SetLayout(bool listMode, int cardSize)
        {
            cardSize = Math.Clamp(cardSize, 0, 2);
            if (ListMode == listMode && _cardSize == cardSize) return;
            if (_renameIndex >= 0) CommitRename();
            if (_previewIndex >= 0) HidePreview();
            _anim.Stop();
            _dragging = false;
            _pressIndex = -1;
            ListMode = listMode;
            _cardSize = cardSize;
            // Rebuild cleanly from scratch: no stale card bounds/renders from the previous layout can survive.
            DisposeAllRenders();
            _cards.Clear();
            _firstIdx = _lastIdx = -1;
            _hoverIndex = -1;
            _hoverAction = CardAction.None;
            _selected.Clear();
            _selectionAnchor = -1;
            _scroll = _target = 0;
            UpdateMetrics();
            UpdateCards(force: true);
            LayoutScrollbar();
            Invalidate();
            ViewportChanged?.Invoke();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x02000000; // WS_CLIPCHILDREN – the hover-preview surface is an overlay child window
                return cp;
            }
        }

        public SmoothClipGrid(Func<int, ClipCard> createCard)
        {
            _createCard = createCard;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            TabStop = true;
            _anim.Tick += (_, _) => OnAnimTick();
            _surface = new VideoSurface { CornerRadius = 10, Enabled = false, Visible = false, BackColor = Theme.Card, FillColor = Theme.WaveBg, PlaceholderTitle = "" };
            Controls.Add(_surface);
            _renameBox = new TextBox
            {
                Visible = false, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Input, ForeColor = Theme.Text,
                Font = Theme.FontButton, PlaceholderText = "Clip name…", MaxLength = 200
            };
            _renameBox.KeyDown += OnRenameKeyDown;
            _renameBox.LostFocus += (_, _) => CommitRename();
            Controls.Add(_renameBox);
        }

        // ------------------------------------------------------------------ Inline rename (no dialog)

        private Rectangle TitleRectFor(ClipCard card)
        {
            var b = card.Bounds;
            if (ListMode)
            {
                var img = ClipCard.ImageRectIn(this, b, listMode: true);
                int firstBtnX = b.X + FooterRect(b.Width, b.Height, CardAction.Rename).X;
                int tx = img.Right + Theme.S(this, 12);
                return new Rectangle(tx, b.Y + Theme.S(this, 8), Math.Max(40, firstBtnX - Theme.S(this, 8) - tx), Theme.S(this, 24));
            }
            int imgH = (int)Math.Round(Math.Max(20, b.Width - Theme.S(this, 12)) * 9.0 / 16.0);
            int ty = b.Y + Theme.S(this, 6) + imgH + Theme.S(this, 8);
            return new Rectangle(b.X + Theme.S(this, 10), ty - Theme.S(this, 2), b.Width - Theme.S(this, 20), Theme.S(this, 26));
        }

        public void BeginRename(ClipCard card)
        {
            if (IsDisposed || card.Owner == null || !_cards.TryGetValue(card.Index, out var active) || !ReferenceEquals(active, card)) return;
            if (_renameIndex >= 0) CommitRename();
            _renameIndex = card.Index;
            _renameOriginal = ClipTitles.IsUntitled(card.Clip) ? string.Empty : card.Clip.Title;
            var r = Rectangle.Intersect(TitleRectFor(card), ClientRectangle);
            if (r.Width < 40 || r.Height < 10) return;
            _renameClosing = true;
            try
            {
                _renameBox.Text = _renameOriginal;
                _renameBox.Bounds = r;
                _renameBox.Visible = true;
                _renameBox.BringToFront();
            }
            finally { _renameClosing = false; }
            InvalidateCardRect(card.Bounds);
            _renameBox.Focus();
            _renameBox.SelectAll();
        }

        private void OnRenameKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                CommitRename();
                Focus();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                CancelRename();
                Focus();
            }
        }

        public void CommitRename()
        {
            if (_renameClosing || _renameIndex < 0) return;
            int idx = _renameIndex;
            string original = _renameOriginal;
            string text = _renameBox.Text.Trim();
            HideRenameBox();
            if (text.Length == 0 || string.Equals(text, original, StringComparison.Ordinal)) return;
            RenameCommitted?.Invoke(idx, text);
        }

        public void CancelRename()
        {
            if (_renameIndex < 0) return;
            HideRenameBox();
        }

        private void HideRenameBox()
        {
            if (_renameIndex < 0) return;
            int idx = _renameIndex;
            _renameIndex = -1;
            _renameClosing = true;
            try { _renameBox.Visible = false; }
            finally { _renameClosing = false; }
            if (!IsDisposed && _cards.TryGetValue(idx, out var card)) InvalidateCardRect(card.Bounds);
        }

        private int ScrollbarReserve => Theme.S(this, 14);
        private int BottomPad => Theme.S(this, 8);
        private int MaxScroll => Math.Max(0, _contentHeight - ClientSize.Height);

        private void NotifyScrollStarted()
        {
            if (_renameIndex >= 0) CommitRename();
            if (_scrollActive) return;
            _scrollActive = true;
            UpdateHover(-1, CardAction.None);
            Cursor = Cursors.Default;
            ScrollStarted?.Invoke();
        }

        private void NotifyScrollEnded()
        {
            if (!_scrollActive) return;
            _scrollActive = false;
            ScrollEnded?.Invoke();
        }

        private void UpdateMetrics()
        {
            int avail = Math.Max(1, ClientSize.Width - ScrollbarReserve);
            if (ListMode)
            {
                _gap = Theme.S(this, 8);
                _columns = 1;
                _cardWidth = avail;
                _cardHeight = ClipCard.ListHeightFor(this);
            }
            else
            {
                _gap = Theme.S(this, 14);
                int minW = Theme.S(this, _cardSize switch { 0 => 188, 1 => 248, _ => 336 });
                _columns = Math.Max(1, (avail + _gap) / (minW + _gap));
                _cardWidth = Math.Max(Theme.S(this, 160), (avail - _columns * _gap) / _columns);
                _cardHeight = ClipCard.HeightForWidth(this, _cardWidth);
            }
            int rows = _itemCount <= 0 ? 0 : (_itemCount + _columns - 1) / _columns;
            _contentHeight = rows == 0 ? 0 : rows * (_cardHeight + _gap) - _gap + BottomPad;
            if (_cardBg == null || _cardBg.Width != _cardWidth || _cardBg.Height != _cardHeight)
            {
                _cardBg?.Dispose();
                using var bg = RenderCardBackground(_cardWidth, _cardHeight, DeviceDpi / 96f);
                _cardBg = new GdiBitmap(bg);
            }
        }

        private static Bitmap RenderCardBackground(int w, int h, float scale)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                var rect = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
                using var path = Theme.RoundRect(rect, 14f * scale);
                using var fill = new SolidBrush(Theme.Card);
                g.FillPath(fill, path);
                using var pen = new Pen(Theme.Border, 1f);
                g.DrawPath(pen, path);
            }
            return bmp;
        }

        public void SetItems(int count, bool keepScroll)
        {
            if (_renameIndex >= 0) CancelRename();
            double saved = keepScroll ? _scroll : 0;
            _itemCount = Math.Max(0, count);
            _anim.Stop();
            _scrollActive = false;
            _dragging = false;
            _pressIndex = -1;
            HidePreview();
            _hoverIndex = -1;
            _hoverAction = CardAction.None;
            DisposeAllRenders();
            _cards.Clear();
            _firstIdx = _lastIdx = -1;
            bool hadSelection = _selected.Count > 0;
            _selected.Clear();
            _selectionAnchor = -1;
            UpdateMetrics();
            _scroll = _target = keepScroll ? Math.Clamp(saved, 0, MaxScroll) : 0;
            UpdateCards(force: true);
            if (hadSelection) SelectionChanged?.Invoke();
            LayoutScrollbar();
            Invalidate();
            ViewportChanged?.Invoke();
        }

        private void DisposeAllRenders()
        {
            foreach (var c in _cards.Values) { try { c.Render?.Dispose(); } catch { /* ignore */ } c.Render = null; }
        }

        private (int First, int Last) ComputeRange()
        {
            if (_itemCount <= 0) return (-1, -1);
            int rowStride = Math.Max(1, _cardHeight + _gap);
            // One row of buffer above/below the viewport: scrolling never shows an empty gap while only a
            // handful of card models exist at any time, even in very large libraries.
            int buffer = Math.Max(rowStride, Theme.S(this, 140));
            int rows = (_itemCount + _columns - 1) / _columns;
            int firstRow = Math.Max(0, (int)Math.Floor((_scroll - buffer) / rowStride));
            int lastRow = Math.Min(rows - 1, (int)Math.Floor((_scroll + ClientSize.Height + buffer) / rowStride));
            return (firstRow * _columns, Math.Min(_itemCount - 1, (lastRow + 1) * _columns - 1));
        }

        private void UpdateCards(bool force = false)
        {
            if (IsDisposed) return;
            var (first, last) = ComputeRange();
            if (!force && first == _firstIdx && last == _lastIdx) { PositionCards(); return; }
            _firstIdx = first;
            _lastIdx = last;
            if (first < 0)
            {
                if (_previewIndex >= 0) HidePreview();
                DisposeAllRenders();
                _cards.Clear();
                _hoverIndex = -1;
                _hoverAction = CardAction.None;
                return;
            }
            foreach (var key in _cards.Keys.ToList())
            {
                if (key < first || key > last)
                {
                    var removed = _cards[key];
                    _cards.Remove(key);
                    removed.Render?.Dispose();
                    removed.Render = null;
                    if (_previewIndex == key) HidePreview();
                    if (_renameIndex == key) CancelRename();
                }
            }
            for (int i = first; i <= last && i < _itemCount; i++)
            {
                if (_cards.ContainsKey(i)) continue;
                var card = _createCard(i);
                if (card == null) continue;
                card.Owner = this;
                _cards[i] = card;
            }
            PositionCards();
            if (_hoverIndex >= 0 && !_cards.ContainsKey(_hoverIndex)) UpdateHover(-1, CardAction.None);
        }

        private void PositionCards()
        {
            int rowStride = _cardHeight + _gap;
            int scrollInt = (int)Math.Round(_scroll);
            foreach (var kv in _cards)
            {
                int row = kv.Key / _columns, col = kv.Key % _columns;
                kv.Value.Bounds = new Rectangle(col * (_cardWidth + _gap), row * rowStride - scrollInt, _cardWidth, _cardHeight);
            }
        }

        // ------------------------------------------------------------------ Card bitmap cache / background render

        private void EnsureRendered(ClipCard card)
        {
            if (card.RenderQueued || card.Owner == null || IsDisposed) return;
            card.RenderQueued = true;
            CardVisual visual;
            try { visual = CardVisual.Create(this, card, _cardWidth, _cardHeight, PreviewSoundOn, ListMode); }
            catch (Exception ex) { Log.Warn("Card snapshot failed", ex); card.RenderQueued = false; return; }
            _inFlight.Add(visual);
            _ = Task.Run(() => RenderCardCore(card, visual));
        }

        private async Task RenderCardCore(ClipCard card, CardVisual visual)
        {
            var sw = Stopwatch.StartNew();
            try { await _renderSlots.WaitAsync().ConfigureAwait(false); } catch { return; }
            Bitmap? bmp = null;
            try { bmp = CardVisual.Render(visual); }
            catch (Exception ex) { Log.Warn("Card rendering failed", ex); }
            finally { _renderSlots.Release(); }
            if (sw.ElapsedMilliseconds > 400) Log.Warn($"Card rendering was slow ({sw.ElapsedMilliseconds} ms, clip #{card.Index}).");
            if (IsDisposed) { bmp?.Dispose(); return; }
            try
            {
                if (IsHandleCreated) BeginInvoke(new Action(() => CompleteRender(card, visual, bmp)));
                else bmp?.Dispose();
            }
            catch { bmp?.Dispose(); }
        }

        private void CompleteRender(ClipCard card, CardVisual visual, Bitmap? bmp)
        {
            _inFlight.Remove(visual);
            card.RenderQueued = false;
            if (IsDisposed || bmp == null) { bmp?.Dispose(); return; }
            if (!_cards.TryGetValue(card.Index, out var active) || !ReferenceEquals(active, card))
            {
                bmp.Dispose();
                return;
            }
            if (visual.Version != card.Version)
            {
                // Content changed while this bitmap was rendering (e.g. thumbnail arrived) – render the new version.
                bmp.Dispose();
                EnsureRendered(card);
                return;
            }
            card.Render?.Dispose();
            card.Render = new GdiBitmap(bmp);
            bmp.Dispose();
            card.RenderVersion = card.Version;
            InvalidateCardRect(card.Bounds);
        }

        public bool IsImageBusy(Image image)
        {
            foreach (var card in _cards.Values)
                if (ReferenceEquals(card.ThumbnailImage, image)) return true;
            foreach (var visual in _inFlight)
                if (ReferenceEquals(visual.Thumbnail, image)) return true;
            return false;
        }

        public void CardContentChanged(ClipCard card)
        {
            if (card.Owner == null || !_cards.TryGetValue(card.Index, out var active) || !ReferenceEquals(active, card)) return;
            InvalidateCardRect(card.Bounds);
            if (card.Render != null) EnsureRendered(card); // re-render in background; keep showing the old bitmap until ready
        }

        // ------------------------------------------------------------------ Scrollbar

        private void LayoutScrollbar()
        {
            if (MaxScroll <= 0 || _itemCount <= 0)
            {
                _trackRect = _thumbRect = Rectangle.Empty;
                return;
            }
            int w = Theme.S(this, 6);
            int x = Width - Theme.S(this, 10);
            int top = Theme.S(this, 4);
            int bottom = Height - Theme.S(this, 4);
            _trackRect = new Rectangle(x, top, w, Math.Max(10, bottom - top));
            int thumbH = Math.Max(Theme.S(this, 40), (int)Math.Round(_trackRect.Height * (ClientSize.Height / (double)Math.Max(1, _contentHeight))));
            thumbH = Math.Min(_trackRect.Height, thumbH);
            int thumbY = _trackRect.Top + (int)Math.Round((_trackRect.Height - thumbH) * (_scroll / MaxScroll));
            _thumbRect = new Rectangle(x, thumbY, w, thumbH);
        }

        // ------------------------------------------------------------------ Animation / scrolling

        private void ApplyScroll()
        {
            UpdateCards();
            LayoutScrollbar();
            Invalidate();
            ViewportChanged?.Invoke();
        }

        private void OnAnimTick()
        {
            double diff = _target - _scroll;
            bool finished = Math.Abs(diff) < 0.35;
            if (finished)
            {
                _scroll = _target;
                _anim.Stop();
            }
            else
            {
                _scroll += diff * 0.28;
            }
            ApplyScroll();
            if (finished && !_dragging)
            {
                UpdateHoverFromCursor();
                NotifyScrollEnded();
            }
        }

        public void ScrollByWheel(int delta)
        {
            if (MaxScroll <= 0) return;
            NotifyScrollStarted();
            _target = Math.Clamp(_target - delta * 1.25, 0, MaxScroll);
            if (!_anim.Enabled) _anim.Start();
        }

        private void ScrollTo(double value, bool animate)
        {
            if (MaxScroll <= 0) return;
            _target = Math.Clamp(value, 0, MaxScroll);
            if (!animate)
            {
                _scroll = _target;
                ApplyScroll();
            }
            else
            {
                NotifyScrollStarted();
                if (!_anim.Enabled) _anim.Start();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollByWheel(e.Delta);
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.PageDown) { ScrollTo(_target + ClientSize.Height * 0.85, animate: true); e.Handled = true; }
            else if (e.KeyCode == Keys.PageUp) { ScrollTo(_target - ClientSize.Height * 0.85, animate: true); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { ScrollTo(0, animate: true); e.Handled = true; }
            else if (e.KeyCode == Keys.End) { ScrollTo(MaxScroll, animate: true); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { ScrollTo(_target + Theme.S(this, 110), animate: true); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { ScrollTo(_target - Theme.S(this, 110), animate: true); e.Handled = true; }
        }

        private double ScrollForThumbTop(int thumbTop)
        {
            if (MaxScroll <= 0) return 0;
            int range = Math.Max(1, _trackRect.Height - _thumbRect.Height);
            double ratio = Math.Clamp((thumbTop - _trackRect.Top) / (double)range, 0, 1);
            return ratio * MaxScroll;
        }

        private bool IsOnScrollbar(Point p) =>
            !_trackRect.IsEmpty && p.X >= Width - Theme.S(this, 17) && _trackRect.Contains(p.X, Math.Clamp(p.Y, _trackRect.Top, _trackRect.Bottom - 1));

        // ------------------------------------------------------------------ Hit testing / hover

        private int IndexAt(Point pt, out CardAction action)
        {
            action = CardAction.None;
            if (_itemCount <= 0 || _columns <= 0) return -1;
            int colStride = _cardWidth + _gap, rowStride = _cardHeight + _gap;
            if (pt.X < 0 || pt.Y < 0) return -1;
            int col = pt.X / colStride;
            if (col >= _columns || pt.X - col * colStride > _cardWidth) return -1;
            int vy = pt.Y + (int)Math.Round(_scroll);
            int row = vy / rowStride;
            if (vy - row * rowStride > _cardHeight) return -1;
            int idx = row * _columns + col;
            if (idx < 0 || idx >= _itemCount) return -1;
            if (!_cards.TryGetValue(idx, out var card)) return -1;
            var b = card.Bounds;
            action = card.HitAction(new Point(pt.X - b.X, vy - b.Y));
            return idx;
        }

        private void InvalidateCardRect(Rectangle b)
        {
            var r = Rectangle.Intersect(b, ClientRectangle);
            if (!r.IsEmpty) Invalidate(r);
        }

        public void InvalidateCard(ClipCard card)
        {
            if (card.Owner == null) return;
            InvalidateCardRect(card.Bounds);
        }

        private void InvalidateScrollbar()
        {
            if (_trackRect.IsEmpty) return;
            var r = _trackRect;
            r.Inflate(Theme.S(this, 4), 0);
            InvalidateCardRect(r);
        }

        private void UpdateHover(int index, CardAction action)
        {
            if (index == _hoverIndex && action == _hoverAction) return;
            int old = _hoverIndex;
            _hoverIndex = index;
            _hoverAction = action;
            if (old >= 0 && _cards.TryGetValue(old, out var oldCard)) InvalidateCardRect(oldCard.Bounds);
            if (index >= 0 && _cards.TryGetValue(index, out var newCard)) InvalidateCardRect(newCard.Bounds);
            if (old != index)
            {
                if (old >= 0) HoverEnd?.Invoke(old);
                if (index >= 0) HoverStart?.Invoke(index);
            }
        }

        private void UpdateHoverFromCursor()
        {
            var p = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(p) || IsOnScrollbar(p)) { UpdateHover(-1, CardAction.None); return; }
            int idx = IndexAt(p, out var action);
            UpdateHover(idx, action);
        }

        public bool IsPointerOver(ClipCard card)
        {
            if (card.Index != _hoverIndex) return false;
            var p = PointToClient(Cursor.Position);
            return ClientRectangle.Contains(p) && IndexAt(p, out _) == card.Index;
        }

        public ClipCard? CardForIndex(int index) => _cards.TryGetValue(index, out var card) ? card : null;

        // ------------------------------------------------------------------ Hover preview overlay

        public void ShowPreview(ClipCard card, FfmpegMediaPlayer player)
        {
            if (!_cards.TryGetValue(card.Index, out var active) || !ReferenceEquals(active, card)) return;
            _previewIndex = card.Index;
            var img = ClipCard.ImageRectIn(this, card.Bounds, ListMode);
            _surface.Bounds = img;
            _surface.Player = player;
            _surface.Visible = true;
            InvalidateCardRect(card.Bounds);
        }

        public void HidePreview()
        {
            if (_previewIndex < 0 && !_surface.Visible) return;
            int idx = _previewIndex;
            _previewIndex = -1;
            _surface.Visible = false;
            _surface.Player = null;
            if (idx >= 0 && _cards.TryGetValue(idx, out var card)) InvalidateCardRect(card.Bounds);
        }

        public void RefreshPreview() => _surface.RefreshFrame();

        // ------------------------------------------------------------------ Mouse

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (IsOnScrollbar(e.Location))
            {
                _anim.Stop();
                _dragging = true;
                NotifyScrollStarted();
                if (_thumbRect.Contains(e.Location)) _dragOffset = e.Y - _thumbRect.Top;
                else
                {
                    _dragOffset = _thumbRect.Height / 2;
                    _scroll = _target = ScrollForThumbTop(e.Y - _dragOffset);
                    ApplyScroll();
                }
                Capture = true;
                InvalidateScrollbar();
                return;
            }
            _pressIndex = IndexAt(e.Location, out _pressAction);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                _scroll = _target = ScrollForThumbTop(e.Y - _dragOffset);
                ApplyScroll();
                return;
            }
            bool nearBar = IsOnScrollbar(e.Location);
            if (nearBar != _thumbHover)
            {
                _thumbHover = nearBar;
                InvalidateScrollbar();
            }
            if (nearBar)
            {
                UpdateHover(-1, CardAction.None);
                Cursor = Cursors.Hand;
                return;
            }
            int idx = IndexAt(e.Location, out var action);
            UpdateHover(idx, action);
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                InvalidateScrollbar();
                if (!_anim.Enabled)
                {
                    UpdateHoverFromCursor();
                    NotifyScrollEnded();
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int idx = IndexAt(e.Location, out var action);
            int pressIdx = _pressIndex;
            var pressAction = _pressAction;
            _pressIndex = -1;
            _pressAction = CardAction.None;
            if (idx >= 0 && idx == pressIdx && action == pressAction)
            {
                bool ctrl = (ModifierKeys & Keys.Control) != 0;
                bool shift = (ModifierKeys & Keys.Shift) != 0;
                // Footer icons (rename, organize, preview sound, folder) always work - even while selecting.
                if (action != CardAction.None)
                {
                    CardActionRequested?.Invoke(idx, action);
                    return;
                }
                if (SelectionMode)
                {
                    // Checkbox-like behaviour in selection mode: plain click toggles this clip, Shift extends the range.
                    ToggleSelect(idx, ctrl: !shift, shift: shift);
                    return;
                }
                if (ctrl || shift)
                {
                    ToggleSelect(idx, ctrl, shift);
                    return;
                }
                CardOpenRequested?.Invoke(idx);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_thumbHover && !_dragging)
            {
                _thumbHover = false;
                InvalidateScrollbar();
            }
            if (!_dragging) UpdateHover(-1, CardAction.None);
            Cursor = Cursors.Default;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_itemCount <= 0)
            {
                HidePreview();
                _trackRect = _thumbRect = Rectangle.Empty;
                return;
            }
            if (_renameIndex >= 0) CommitRename();
            double saved = _scroll;
            UpdateMetrics();
            _scroll = _target = Math.Clamp(saved, 0, MaxScroll);
            if (_previewIndex >= 0) ScrollStarted?.Invoke(); // let the page stop the preview player (calls HidePreview)
            UpdateCards(force: true);
            LayoutScrollbar();
            Invalidate();
            ViewportChanged?.Invoke();
        }

        // ------------------------------------------------------------------ Painting

        private string HintFor(ClipCard card, CardAction action) => action != CardAction.None
            ? action switch
            {
                CardAction.Rename => "Rename",
                CardAction.Organize => "Organize: category, tags, hide",
                CardAction.PreviewSound => PreviewSoundOn ? "Preview sound: on – click to mute" : "Preview sound: off – click to unmute",
                _ => "Show in folder"
            }
            : SelectionMode
                ? (_selected.Contains(card.Index) ? "Selected – click to deselect" : "Click to select")
                : "Click to open";

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_cardBg == null) return;
            var clipRect = e.ClipRectangle;
            var pendingTitles = new List<ClipCard>();
            ClipCard? hovered = null;
            IntPtr hDst = g.GetHdc();
            try
            {
                if (_cards.Count > 0)
                {
                    foreach (var kv in _cards)
                    {
                        var card = kv.Value;
                        var b = card.Bounds;
                        if (!b.IntersectsWith(clipRect)) continue;
                        if (card.Render != null)
                        {
                            FastGdi.Blit(hDst, b.X, b.Y, card.Render.Width, card.Render.Height, card.Render.Hdc);
                        }
                        else
                        {
                            FastGdi.Blit(hDst, b.X, b.Y, _cardBg.Width, _cardBg.Height, _cardBg.Hdc);
                            pendingTitles.Add(card);
                        }
                        if (kv.Key == _renameIndex)
                        {
                            // Hide the cached title while the inline rename editor is open on this card.
                            var tr = TitleRectFor(card);
                            FastGdi.Fill(hDst, tr.X, tr.Y, tr.Width, tr.Height, Theme.Card);
                        }
                        if (card.Render == null || card.RenderVersion != card.Version) EnsureRendered(card);
                        if (kv.Key == _hoverIndex) hovered = card;
                    }
                }
                if (hovered != null)
                {
                    var b = hovered.Bounds;
                    if (_hoverAction != CardAction.None)
                    {
                        var r = FooterRect(b.Width, b.Height, _hoverAction);
                        FastGdi.FillRound(hDst, new Rectangle(b.X + r.X, b.Y + r.Y, r.Width, r.Height), Theme.CardAlt, Theme.S(this, 8));
                    }
                    if (!ListMode)
                    {
                        // Clear the footer hint area (the cached card bitmap has no hint text)
                        int firstBtnX = b.X + FooterRect(b.Width, b.Height, CardAction.Rename).X;
                        int hx = b.X + Theme.S(this, 10);
                        int hy = b.Y + b.Height - Theme.S(this, 8) - Theme.S(this, 28);
                        FastGdi.Fill(hDst, hx, hy, Math.Max(0, firstBtnX - Theme.S(this, 14) - hx), Theme.S(this, 28), Theme.Card);
                    }
                }
                if (MaxScroll > 0 && !_trackRect.IsEmpty)
                {
                    int radius = _trackRect.Width / 2;
                    FastGdi.FillRound(hDst, _trackRect, Theme.Blend(Theme.Bg, Theme.Border, 90f / 255f), radius);
                    Color thumbColor = _dragging || _thumbHover ? Theme.Accent : Theme.Blend(Theme.Bg, Theme.Accent, 165f / 255f);
                    FastGdi.FillRound(hDst, _thumbRect, thumbColor, radius);
                }
            }
            finally { g.ReleaseHdc(hDst); }

            // Placeholder titles for cards still rendering in the background
            foreach (var card in pendingTitles)
            {
                if (card.Index == _renameIndex) continue;
                var b = card.Bounds;
                string title = ClipTitles.DisplayTitle(card.Clip);
                bool untitled = ClipTitles.IsUntitled(card.Clip);
                if (untitled && ClipTitles.SplitMonitors(card.Clip.Monitors).Length > 0) title += "  ·  " + ClipTitles.AutoTitle(card.Clip.Monitors);
                var tr = TitleRectFor(card);
                if (!ListMode)
                {
                    int imgH = (int)Math.Round(Math.Max(20, b.Width - Theme.S(this, 12)) * 9.0 / 16.0);
                    int ty = b.Y + Theme.S(this, 6) + imgH + Theme.S(this, 8);
                    tr = new Rectangle(b.X + Theme.S(this, 12), ty, b.Width - Theme.S(this, 24), Theme.S(this, 22));
                }
                TextRenderer.DrawText(g, title, Theme.FontButton, tr, untitled ? Theme.TextMuted : Theme.Text, Theme.LeftCenter);
            }

            // Hover overlay: accent border, hint text and the hovered footer icon (drawn directly – fast enough for a single card)
            if (hovered != null)
            {
                var b = hovered.Bounds;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.DrawRound(g, Theme.Alpha(Theme.Accent, 130), Theme.S(this, 1.6f), new RectangleF(b.X + 0.5f, b.Y + 0.5f, b.Width - 1f, b.Height - 1f), Theme.S(this, ListMode ? 12 : 14));
                if (!ListMode)
                {
                    int hx = b.X + Theme.S(this, 12);
                    int firstBtnX = b.X + FooterRect(b.Width, b.Height, CardAction.Rename).X;
                    int hy = b.Y + b.Height - Theme.S(this, 8) - Theme.S(this, 28);
                    TextRenderer.DrawText(g, HintFor(hovered, _hoverAction), Theme.FontTiny, new Rectangle(hx, hy, Math.Max(10, firstBtnX - hx - Theme.S(this, 6)), Theme.S(this, 28)), Theme.Accent, Theme.LeftCenter);
                }
                if (_hoverAction != CardAction.None)
                {
                    var r = FooterRect(b.Width, b.Height, _hoverAction);
                    var icon = _hoverAction switch
                    {
                        CardAction.Rename => AppIcon.Pencil,
                        CardAction.Organize => AppIcon.Tag,
                        CardAction.PreviewSound => PreviewSoundOn ? AppIcon.MusicNote : AppIcon.MusicNoteOff,
                        _ => AppIcon.Folder
                    };
                    Color col = _hoverAction == CardAction.PreviewSound ? (PreviewSoundOn ? Theme.Accent : Theme.Text) : Theme.Text;
                    float ic = Theme.S(this, 14);
                    Theme.DrawIcon(g, icon, new RectangleF(b.X + r.X + (r.Width - ic) / 2f, b.Y + r.Y + (r.Height - ic) / 2f, ic, ic), col);
                }
            }

            // Multi-select overlay: accent border + check badge on every selected card.
            if (_selected.Count > 0)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (var kv in _cards)
                {
                    if (!_selected.Contains(kv.Key)) continue;
                    var b = kv.Value.Bounds;
                    if (!b.IntersectsWith(clipRect)) continue;
                    Theme.DrawRound(g, Theme.Accent, Theme.S(this, 2.2f), new RectangleF(b.X + 1f, b.Y + 1f, b.Width - 2f, b.Height - 2f), Theme.S(this, ListMode ? 12 : 14));
                    float d = Theme.S(this, 22);
                    var cr = new RectangleF(b.Right - d - Theme.S(this, 8), b.Y + Theme.S(this, 8), d, d);
                    using (var fill = new SolidBrush(Theme.Accent)) g.FillEllipse(fill, cr);
                    float ic = d * 0.58f;
                    Theme.DrawIcon(g, AppIcon.Check, new RectangleF(cr.X + (d - ic) / 2f, cr.Y + (d - ic) / 2f, ic, ic), Theme.OnAccent);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _anim.Stop();
                _anim.Dispose();
                DisposeAllRenders();
                _cards.Clear();
                _cardBg?.Dispose(); _cardBg = null;
                _renderSlots.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private readonly MainForm _host;
    private readonly SearchBox _searchBox;
    private readonly DropdownBox _sourceBox, _titleBox, _monitorBox, _presenceBox, _deviceBox, _categoryBox, _visibilityBox, _sortBox;
    private readonly FlatButton _refreshButton, _selectButton;
    private readonly DropdownBox _viewBox;
    private readonly Label _countLabel;
    private readonly SmoothClipGrid _grid;
    private readonly Label _emptyLabel;
    private readonly List<(string Label, int X, int Width)> _filterLabels = [];
    private readonly Panel _batchPanel;
    private readonly Label _batchLabel;
    private readonly FlatButton _batchAllButton, _batchOrganizeButton, _batchHideButton, _batchShowButton, _batchDeleteButton, _batchCancelButton;
    private bool _batchBusy;

    private List<LibraryClip> _allClips = [];
    private List<LibraryClip> _filteredClips = [];
    private string _librarySignature = string.Empty;
    private DateTime _lastAutoSyncUtc = DateTime.MinValue;
    private readonly Dictionary<string, Bitmap> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _thumbOrder = new();
    private readonly List<Bitmap> _retiredThumbs = [];
    private readonly System.Windows.Forms.Timer _searchDebounce = new() { Interval = 180 };
    private readonly List<string> _monitorValues = ["all"];
    private readonly List<string> _presenceValues = ["all", "local", "cloudOnly", "notInCloud", "both"];
    private readonly List<string> _deviceValues = ["all"];
    private readonly List<string> _categoryValues = ["all", "uncategorized"];
    private readonly List<string> _hiddenValues = ["visible", "hidden", "all"];
    private bool _syncing, _loadingMonitorOptions;

    // Hover preview
    private readonly System.Windows.Forms.Timer _previewCue = new() { Interval = 380 };
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 33 };
    private readonly SemaphoreSlim _thumbGate = new(3);
    private FfmpegMediaPlayer? _previewPlayer;
    private ClipCard? _previewCard, _cueCard;

    public LibraryPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _searchBox = new SearchBox { PlaceholderText = "Search clips: title, monitor, device, date, “untitled” …" };
        _searchBox.TextChanged += (_, _) => { _searchDebounce.Stop(); _searchDebounce.Start(); };
        _searchBox.Submitted += (_, _) => { _searchDebounce.Stop(); ApplyFilter(); };
        _searchBox.EscapePressed += (_, _) => { if (_grid != null && !_grid.IsDisposed) _grid.Focus(); };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); ApplyFilter(); };
        Controls.Add(_searchBox);

        _sourceBox = MakeFilterBox(["All sources", "ClipStudio", "Medal Import", "External"]);
        _sourceBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        _titleBox = MakeFilterBox(["All titles", "Untitled only", "Named only"]);
        _titleBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        _monitorBox = MakeFilterBox(["All monitors", "Audio only"]);
        _monitorBox.SelectedIndexChanged += (_, _) => { if (!_loadingMonitorOptions) ApplyFilter(); };
        _presenceBox = MakeFilterBox(["All clips", "This PC", "Cloud only", "Only this PC", "PC + Cloud"]);
        _presenceBox.SelectedIndexChanged += (_, _) => { if (!_loadingMonitorOptions) ApplyFilter(); };
        _deviceBox = MakeFilterBox(["All devices"]);
        _deviceBox.SelectedIndexChanged += (_, _) => { if (!_loadingMonitorOptions) ApplyFilter(); };
        _categoryBox = MakeFilterBox(["All categories", "Uncategorized"]);
        _categoryBox.SelectedIndexChanged += (_, _) => { if (!_loadingMonitorOptions) ApplyFilter(); };
        _visibilityBox = MakeFilterBox(["Visible clips", "Hidden clips", "All clips"]);
        _visibilityBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        _sortBox = MakeFilterBox(["Newest first", "Oldest first", "Title A–Z", "Largest first", "Longest first"]);
        _sortBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        Controls.AddRange([_sourceBox, _titleBox, _monitorBox, _presenceBox, _deviceBox, _categoryBox, _visibilityBox, _sortBox]);

        _refreshButton = new FlatButton { Text = "Refresh", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _refreshButton.Click += async (_, _) => await SyncAsync(true);
        Controls.Add(_refreshButton);

        _viewBox = new DropdownBox { BackColor = Theme.Card };
        _viewBox.SetItems(["Grid – Small cards", "Grid – Medium cards", "Grid – Large cards", "List view"], 1, raiseEvent: false);
        _viewBox.SelectedIndexChanged += (_, _) => OnViewModeChanged();
        Controls.Add(_viewBox);

        _selectButton = new FlatButton { Text = "Select", Icon = AppIcon.Check, IconSize = 13, Style = ButtonStyle.Dark, Radius = 11, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _selectButton.Click += (_, _) => ToggleSelectionMode();
        Controls.Add(_selectButton);

        _batchPanel = new Panel { BackColor = Theme.Bg, Visible = false };
        _batchLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.Accent, Font = Theme.FontLabel, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        FlatButton BatchBtn(string text, AppIcon icon, ButtonStyle style = ButtonStyle.Dark) => new()
        {
            Text = text, Icon = icon, IconSize = 13, Style = style,
            AccentOverride = style == ButtonStyle.Primary ? Theme.Accent : null,
            Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall
        };
        _batchAllButton = BatchBtn("All", AppIcon.Check);
        _batchOrganizeButton = BatchBtn("Tags & category…", AppIcon.Tag, ButtonStyle.Primary);
        _batchHideButton = BatchBtn("Hide", AppIcon.External);
        _batchShowButton = BatchBtn("Show", AppIcon.Check);
        _batchDeleteButton = BatchBtn("Delete", AppIcon.Trash);
        _batchDeleteButton.ForegroundOverride = Theme.Red;
        _batchCancelButton = BatchBtn("Cancel", AppIcon.Stop);
        _batchAllButton.Click += (_, _) => { if (!_batchBusy) _grid.SelectAll(); };
        _batchOrganizeButton.Click += async (_, _) => await BatchOrganizeSelectedAsync();
        _batchHideButton.Click += async (_, _) => await BatchSetVisibilityAsync(true);
        _batchShowButton.Click += async (_, _) => await BatchSetVisibilityAsync(false);
        _batchDeleteButton.Click += async (_, _) => await BatchDeleteSelectedAsync();
        _batchCancelButton.Click += (_, _) => { if (!_batchBusy) { _grid.SetSelectionMode(false); } };
        _batchPanel.Controls.AddRange([_batchLabel, _batchAllButton, _batchOrganizeButton, _batchHideButton, _batchShowButton, _batchDeleteButton, _batchCancelButton]);
        Controls.Add(_batchPanel);

        _countLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, Text = "", TextAlign = ContentAlignment.MiddleLeft };
        Controls.Add(_countLabel);

        _grid = new SmoothClipGrid(CreateCardAt) { PreviewSoundOn = _host.Settings.PreviewSoundEnabled };
        _grid.ViewportChanged += () =>
        {
            if (_previewPlayer != null) StopPreview();
            // Do not start thumbnail extraction while the grid is animating – keeps scrolling buttery smooth.
            if (!_grid.IsScrolling) LoadVisibleThumbs();
        };
        _grid.ScrollStarted += StopPreview;
        _grid.ScrollEnded += () => LoadVisibleThumbs();
        _grid.CardOpenRequested += idx => { if (idx >= 0 && idx < _filteredClips.Count) OpenViewer(_filteredClips[idx]); };
        _grid.CardActionRequested += (idx, action) =>
        {
            if (idx < 0 || idx >= _filteredClips.Count) return;
            var clip = _filteredClips[idx];
            switch (action)
            {
                case CardAction.Rename:
                    var card = _grid.CardForIndex(idx);
                    if (card != null) _grid.BeginRename(card);
                    break;
                case CardAction.Organize: _ = OrganizeClipAsync(clip); break;
                case CardAction.PreviewSound: TogglePreviewSoundFromCard(); break;
                case CardAction.Folder: OpenClipInExplorer(clip); break;
            }
        };
        _grid.RenameCommitted += (idx, title) =>
        {
            if (idx >= 0 && idx < _filteredClips.Count) _ = CommitRenameAsync(_filteredClips[idx], title);
        };
        _grid.HoverStart += idx => { var card = _grid.CardForIndex(idx); if (card != null) OnCardHoverStart(card); };
        _grid.HoverEnd += OnCardHoverEnd;
        _grid.SelectionChanged += UpdateSelectionUi;
        Controls.Add(_grid);

        _emptyLabel = new Label
        {
            BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontTitle, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
            Text = "No clips found.\n\nStart the Clip Buffer and press F9, or import Medal clips.\nThe library is built exclusively from the MKV files in the “clips” folder."
        };
        Controls.Add(_emptyLabel);

        _previewCue.Tick += (_, _) =>
        {
            _previewCue.Stop();
            if (_cueCard != null && _grid.IsPointerOver(_cueCard)) StartPreview(_cueCard);
        };
        _previewTimer.Tick += (_, _) => { if (_previewCard != null && _previewPlayer != null) _grid.RefreshPreview(); };
        ApplyViewSettings();
        UpdateSelectionUi();
        // Initial sync is owned by MainForm (single ffprobe pass at startup instead of two parallel runs).
    }

    private static DropdownBox MakeFilterBox(string[] items)
    {
        var b = new DropdownBox { BackColor = Theme.Card };
        b.SetItems(items, 0);
        return b;
    }

    public void OnActivated()
    {
        // No rebuild on tab switch: cards, thumbnails and scroll position stay; sync quietly when needed.
        RefreshCloudBadges();
        if (_grid.PreviewSoundOn != _host.Settings.PreviewSoundEnabled) SetPreviewSoundState(_host.Settings.PreviewSoundEnabled);
        if (_grid.ListMode != _host.Settings.LibraryListView || _viewBox.SelectedIndex != ViewModeIndex(_host.Settings)) ApplyViewSettings();
        if ((DateTime.UtcNow - _lastAutoSyncUtc).TotalSeconds > 20) _ = SyncAsync(false);
    }

    private static int ViewModeIndex(AppSettings s) => s.LibraryListView ? 3 : Math.Clamp(s.LibraryCardSize, 0, 2);

    private void OnViewModeChanged()
    {
        int idx = _viewBox.SelectedIndex;
        if (idx < 0) return;
        var s = _host.Settings;
        bool list = idx == 3;
        int size = list ? s.LibraryCardSize : idx;
        if (s.LibraryListView == list && s.LibraryCardSize == size) return;
        StopPreview();
        s.LibraryListView = list;
        s.LibraryCardSize = size;
        _host.MarkSettingsDirty();
        _grid.SetLayout(list, size);
        LoadVisibleThumbs();
    }

    /// <summary>Applies list/grid view and card size from settings to the grid and the view dropdown.</summary>
    private void ApplyViewSettings()
    {
        var s = _host.Settings;
        _viewBox.SelectIndexSilent(ViewModeIndex(s));
        _grid.SetLayout(s.LibraryListView, s.LibraryCardSize);
        LoadVisibleThumbs();
    }

    /// <summary>Updates the music-note icon on all cards when the global hover-preview sound setting changed.</summary>
    private void SetPreviewSoundState(bool on)
    {
        _grid.PreviewSoundOn = on;
        foreach (var card in _grid.Cards.ToList())
        {
            card.Version++;
            _grid.CardContentChanged(card);
        }
    }

    private void TogglePreviewSoundFromCard()
    {
        bool on = !_host.Settings.PreviewSoundEnabled;
        _host.Settings.PreviewSoundEnabled = on;
        _host.MarkSettingsDirty();
        SetPreviewSoundState(on);
        _host.SettingsPageControl?.RefreshFromSettings();
        _host.SetToast(on ? "Preview sound ON – hover previews now play audio." : "Preview sound OFF – hover previews are muted.", on ? ToastKind.Info : ToastKind.Warning, 3);
        if (_previewCard != null && _previewPlayer != null)
        {
            var card = _previewCard;
            StopPreview();
            StartPreview(card);
        }
    }

    /// <summary>Starts a background library sync (e.g. after the data folder changed).</summary>
    internal void TriggerSync() => _ = SyncAsync(false);

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) StopPreview();
    }

    // ------------------------------------------------------------------ Data

    private async Task SyncAsync(bool manual)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            if (string.IsNullOrWhiteSpace(_host.FfprobePath) || !File.Exists(_host.FfprobePath))
            {
                _countLabel.Text = "ffprobe not found - the library cannot be synchronized.";
                if (manual) ReloadFromLibrary(force: true);
                _syncing = false;
                return;
            }
            if (manual) _countLabel.Text = "Synchronizing library with the MKV files …";
            var res = await Task.Run(() => _host.Library.SyncAsync());
            _syncing = false;
            _lastAutoSyncUtc = DateTime.UtcNow;
            // Only rebuild when something really changed (lazy, no flicker on tab switch / viewer close).
            if (manual || res.Probed > 0 || res.Removed > 0) ReloadFromLibrary(force: manual);
            if (manual) _host.SetToast(res.Probed > 0 || res.Removed > 0 ? $"Library synchronized: {res.Probed} new/changed, {res.Removed} removed." : "Library is up to date.", ToastKind.Info, 3.5);
        }
        catch (Exception ex)
        {
            Log.Error("Library sync failed", ex);
            _syncing = false;
            _countLabel.Text = "Sync error: " + ex.Message;
        }
    }

    public void ReloadFromLibrary() => ReloadFromLibrary(force: false);

    /// <summary>
    /// Reloads the clip list lazily. When nothing changed (same ids/titles/presence/device), the grid is left untouched
    /// (no flicker, scroll position and thumbnails stay); only real changes rebuild the visible range.
    /// </summary>
    public void ReloadFromLibrary(bool force)
    {
        if (IsDisposed) return;
        List<LibraryClip> merged;
        try { merged = _host.GetMergedLibraryClips(); }
        catch (Exception ex) { Log.Warn("Library could not be read", ex); merged = []; }
        string signature = BuildLibrarySignature(merged);
        if (!force && signature == _librarySignature)
        {
            RefreshCloudBadges();
            return;
        }
        bool keepScroll = _librarySignature.Length > 0 && _allClips.Count > 0;
        StopPreview();
        _librarySignature = signature;
        _allClips = merged;
        UpdateMonitorOptions();
        UpdateDeviceOptions();
        UpdateCategoryOptions();
        ApplyFilter(keepScroll);
    }

    private static string BuildLibrarySignature(IReadOnlyList<LibraryClip> clips)
    {
        var sb = new StringBuilder(clips.Count * 96);
        foreach (var c in clips)
        {
            sb.Append(c.Id).Append('|').Append(c.Title).Append('|')
              .Append(c.IsCloud ? '1' : '0').Append(c.IsCloudOnly ? '1' : '0').Append(c.CloudTombstone ? '1' : '0')
              .Append(c.PendingUpload ? '1' : '0').Append(c.Pinned ? '1' : '0').Append('|')
              .Append(c.DeviceName).Append('|').Append(c.CloudUpdatedAt).Append('|').Append(c.SizeBytes).Append('|')
              .Append(c.Category).Append('|').Append(c.Tags).Append('|').Append(c.Hidden ? '1' : '0').Append('|')
              .Append(c.FilePath).Append('\n');
        }
        return sb.ToString();
    }

    private void UpdateDeviceOptions()
    {
        var devices = new List<string>();
        foreach (var c in _allClips)
        {
            string? dn = c.DeviceName;
            if (string.IsNullOrWhiteSpace(dn) && c.IsLocal && !c.IsCloudOnly) dn = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(dn) && !devices.Contains(dn!, StringComparer.OrdinalIgnoreCase)) devices.Add(dn!);
        }
        devices.Sort(StringComparer.OrdinalIgnoreCase);
        var values = new List<string> { "all" };
        values.AddRange(devices);
        if (values.SequenceEqual(_deviceValues, StringComparer.OrdinalIgnoreCase) && _deviceBox.Items.Count == values.Count) return;
        string current = _deviceBox.SelectedIndex >= 0 && _deviceBox.SelectedIndex < _deviceValues.Count ? _deviceValues[_deviceBox.SelectedIndex] : "all";
        _loadingMonitorOptions = true;
        _deviceValues.Clear();
        _deviceValues.AddRange(values);
        var items = new List<string> { "All devices" };
        items.AddRange(devices);
        _deviceBox.SetItems(items, Math.Max(0, values.FindIndex(v => string.Equals(v, current, StringComparison.OrdinalIgnoreCase))));
        _loadingMonitorOptions = false;
    }

    /// <summary>Updates presence/upload badges on the active cards without rebuilding the grid (called on queue progress).</summary>
    public void RefreshCloudBadges()
    {
        if (IsDisposed || _grid is null || _grid.IsDisposed) return;
        foreach (var card in _grid.Cards)
        {
            var clip = card.Clip;
            var st = _host.CloudQueue.GetStatus(clip.Id);
            string? previous = clip.PendingState;
            bool wasPending = clip.PendingUpload;
            clip.PendingUpload = st.Pending;
            clip.PendingState = st.State;
            clip.CloudError = st.Error;
            if (wasPending != st.Pending || previous != st.State)
            {
                card.Version++;
                _grid.CardContentChanged(card);
            }
        }
    }

    private void UpdateMonitorOptions()
    {
        var labels = new List<string>();
        foreach (var c in _allClips)
            foreach (var m in ClipTitles.SplitMonitors(c.Monitors))
                if (!labels.Contains(m, StringComparer.OrdinalIgnoreCase)) labels.Add(m);
        labels = labels.OrderBy(l => l, Comparer<string>.Create(ClipNaming.CompareMonitorLabels)).ToList();
        var values = new List<string> { "all", "none" };
        values.AddRange(labels);
        if (values.SequenceEqual(_monitorValues) && _monitorBox.Items.Count == values.Count) return;
        string? current = _monitorBox.SelectedIndex >= 0 && _monitorBox.SelectedIndex < _monitorValues.Count ? _monitorValues[_monitorBox.SelectedIndex] : "all";
        _loadingMonitorOptions = true;
        _monitorValues.Clear();
        _monitorValues.AddRange(values);
        var items = new List<string> { "All monitors", "Audio only (no video)" };
        items.AddRange(labels);
        _monitorBox.SetItems(items, Math.Max(0, values.IndexOf(current)));
        _loadingMonitorOptions = false;
    }

    private void UpdateCategoryOptions()
    {
        var categories = new List<string>();
        foreach (var c in _allClips)
        {
            string cat = (c.Category ?? string.Empty).Trim();
            if (cat.Length > 0 && !categories.Contains(cat, StringComparer.OrdinalIgnoreCase)) categories.Add(cat);
        }
        categories.Sort(StringComparer.OrdinalIgnoreCase);
        var values = new List<string> { "all", "uncategorized" };
        values.AddRange(categories);
        if (values.SequenceEqual(_categoryValues, StringComparer.OrdinalIgnoreCase) && _categoryBox.Items.Count == values.Count) return;
        string current = _categoryBox.SelectedIndex >= 0 && _categoryBox.SelectedIndex < _categoryValues.Count ? _categoryValues[_categoryBox.SelectedIndex] : "all";
        _loadingMonitorOptions = true;
        _categoryValues.Clear();
        _categoryValues.AddRange(values);
        var items = new List<string> { "All categories", "Uncategorized" };
        items.AddRange(categories);
        _categoryBox.SetItems(items, Math.Max(0, values.FindIndex(v => string.Equals(v, current, StringComparison.OrdinalIgnoreCase))));
        _loadingMonitorOptions = false;
    }

    private LibraryQuery BuildQuery() => new()
    {
        Text = _searchBox.Text,
        Source = _sourceBox.SelectedIndex switch { 1 => "clipstudio", 2 => "medal", 3 => "external", _ => "all" },
        TitleKind = _titleBox.SelectedIndex switch { 1 => "untitled", 2 => "named", _ => "all" },
        Monitor = _monitorBox.SelectedIndex >= 0 && _monitorBox.SelectedIndex < _monitorValues.Count ? _monitorValues[_monitorBox.SelectedIndex] : "all",
        Presence = _presenceBox.SelectedIndex >= 0 && _presenceBox.SelectedIndex < _presenceValues.Count ? _presenceValues[_presenceBox.SelectedIndex] : "all",
        Device = _deviceBox.SelectedIndex >= 0 && _deviceBox.SelectedIndex < _deviceValues.Count ? _deviceValues[_deviceBox.SelectedIndex] : "all",
        Category = _categoryBox.SelectedIndex >= 0 && _categoryBox.SelectedIndex < _categoryValues.Count ? _categoryValues[_categoryBox.SelectedIndex] : "all",
        HiddenMode = _visibilityBox.SelectedIndex >= 0 && _visibilityBox.SelectedIndex < _hiddenValues.Count ? _hiddenValues[_visibilityBox.SelectedIndex] : "visible",
        Sort = _sortBox.SelectedIndex switch { 1 => "oldest", 2 => "title", 3 => "largest", 4 => "longest", _ => "newest" }
    };

    private void ApplyFilter(bool keepScroll = false)
    {
        if (IsDisposed || _grid is null) return;
        StopPreview();
        var query = BuildQuery();
        _filteredClips = query.Apply(_allClips);
        int total = _allClips.Count;
        int visibleTotal = _allClips.Count(c => !c.Hidden);
        int hiddenTotal = _allClips.Count(c => c.Hidden);
        int untitledCount = _allClips.Count(c => ClipTitles.IsUntitled(c));
        bool filteredActive = query.Text.Trim().Length > 0 || query.Source != "all" || query.TitleKind != "all" || query.Monitor != "all" || query.Presence != "all" || query.Device != "all" || query.Category != "all" || query.HiddenMode != "visible";
        if (total == 0) _countLabel.Text = "No clips in the library.";
        else
        {
            string left = filteredActive
                ? $"{_filteredClips.Count} of {(query.HiddenMode == "hidden" ? hiddenTotal : total)} clips ({untitledCount} untitled)"
                : $"{visibleTotal} clips · {untitledCount} untitled" + (hiddenTotal > 0 ? $" · {hiddenTotal} hidden" : string.Empty);
            if (_host.Settings.Cloud.Enabled) left += $" · {CloudIndexSummary()}";
            _countLabel.Text = left;
        }

        bool keep = keepScroll && _grid.Visible;
        _grid.Visible = _filteredClips.Count > 0;
        _emptyLabel.Visible = _filteredClips.Count == 0;
        if (_filteredClips.Count == 0)
            _emptyLabel.Text = total == 0 && !filteredActive
                ? "No clips yet.\n\nStart the Clip Buffer and press F9, or import Medal clips.\nThe library is built exclusively from the MKV files in the “clips” folder."
                : total > 0 && visibleTotal == 0 && !filteredActive
                    ? "All clips are hidden.\n\nSwitch the Visibility filter to “Hidden clips” or “All clips” to see them again."
                    : "No clips match the current search or filters.\n\nTry clearing the search box or choosing “All …” in the filters.";
        _grid.SetItems(_filteredClips.Count, keep);
        LoadVisibleThumbs();
    }

    /// <summary>Factory for the virtualized grid: creates the card model for a filtered clip index.</summary>
    private ClipCard CreateCardAt(int index)
    {
        var card = new ClipCard(_filteredClips[index], index);
        AttachThumbFromCache(card);
        return card;
    }

    private static string? ThumbCacheKey(LibraryClip clip)
    {
        if (clip.VideoTracks <= 0) return null;
        bool cloudOnly = clip.IsCloudOnly || (string.IsNullOrEmpty(clip.FilePath) && clip.IsCloud);
        if (cloudOnly) return CloudThumbs.FindCached(AppPaths.DataDir, clip.Id, clip.CloudUpdatedAt);
        return ThumbnailService.PathFor(AppPaths.DataDir, clip);
    }

    private void AttachThumbFromCache(ClipCard card)
    {
        string? key = ThumbCacheKey(card.Clip);
        if (key == null) return;
        if (_thumbCache.TryGetValue(key, out var cached) && cached != null)
        {
            card.ThumbnailImage = cached;
            card.HasThumbRequest = true;
            TouchThumbOrder(key);
        }
    }

    private void TouchThumbOrder(string key)
    {
        _thumbOrder.Remove(key);
        _thumbOrder.AddLast(key);
    }

    private void PutCachedThumb(string key, Bitmap image)
    {
        if (_thumbCache.TryGetValue(key, out var old) && ReferenceEquals(old, image)) { TouchThumbOrder(key); return; }
        _thumbCache[key] = image;
        TouchThumbOrder(key);
        while (_thumbOrder.Count > ThumbCacheLimit && _thumbOrder.First != null)
        {
            string oldKey = _thumbOrder.First.Value;
            _thumbOrder.RemoveFirst();
            if (!_thumbCache.Remove(oldKey, out var evicted) || evicted == null) continue;
            // Bitmaps still shown by a card or used by an in-flight card render stay alive until the page is disposed.
            if (_grid != null && !_grid.IsDisposed && _grid.IsImageBusy(evicted)) _retiredThumbs.Add(evicted);
            else evicted.Dispose();
        }
    }

    private string CloudIndexSummary()
    {
        if (!_host.Settings.Cloud.IsConfigured) return "cloud not configured";
        if (!_host.CloudIndex.Online) return "cloud offline";
        return _host.CloudIndex.Clips.Count + " in cloud";
    }

    /// <summary>Loads thumbnails only for visible cards (plus some look-ahead) – important for large libraries.</summary>
    private void LoadVisibleThumbs()
    {
        if (_grid is null || _grid.IsDisposed || !_grid.Visible) return;
        var view = _grid.ClientRectangle;
        view.Inflate(Theme.S(this, 12), Theme.S(this, 260));
        foreach (var card in _grid.Cards.ToList())
        {
            if (card.HasThumbRequest) continue;
            if (card.Clip.VideoTracks <= 0) continue;
            if (card.ThumbnailImage != null) { card.HasThumbRequest = true; continue; }
            if (!card.Bounds.IntersectsWith(view)) continue;
            card.HasThumbRequest = true;
            _ = LoadThumbAsync(card);
        }
    }

    private async Task LoadThumbAsync(ClipCard card)
    {
        bool cloudOnly = card.Clip.IsCloudOnly || (!File.Exists(card.Clip.FilePath) && card.Clip.IsCloud);
        string? path;
        if (cloudOnly)
        {
            path = CloudThumbs.FindCached(AppPaths.DataDir, card.Clip.Id, card.Clip.CloudUpdatedAt);
            if (path == null)
            {
                try { await _thumbGate.WaitAsync(); } catch { return; }
                try
                {
                    if (IsDisposed) return;
                    path = await CloudThumbs.EnsureAsync(_host.CloudApi, card.Clip, AppPaths.DataDir);
                }
                catch { path = null; }
                finally { _thumbGate.Release(); }
            }
        }
        else
        {
            path = ThumbnailService.PathFor(AppPaths.DataDir, card.Clip);
            bool cached = false;
            try { cached = File.Exists(path) && new FileInfo(path).Length > 500; } catch { /* ignore */ }
            if (!cached)
            {
                try { await _thumbGate.WaitAsync(); } catch { return; }
                try
                {
                    if (IsDisposed) return;
                    path = await Task.Run(() => ThumbnailService.EnsureAsync(card.Clip, AppPaths.DataDir, _host.FfmpegPath));
                }
                catch { path = null; }
                finally { _thumbGate.Release(); }
            }
        }
        if (path == null) return;
        Bitmap? img = null;
        if (_thumbCache.TryGetValue(path, out var cachedImg) && cachedImg != null)
        {
            TouchThumbOrder(path);
            img = cachedImg;
        }
        else
        {
            string p = path;
            Bitmap? decoded = await Task.Run(() =>
            {
                try
                {
                    using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var tmp = Image.FromStream(fs);
                    return new Bitmap(tmp);
                }
                catch (Exception ex)
                {
                    Log.Warn("Thumbnail could not be loaded: " + p, ex);
                    return null;
                }
            });
            if (decoded == null) return;
            if (_thumbCache.TryGetValue(path, out cachedImg) && cachedImg != null)
            {
                decoded.Dispose();
                img = cachedImg;
            }
            else
            {
                PutCachedThumb(path, decoded);
                img = decoded;
            }
        }
        ApplyThumb(card, img);
    }

    private void ApplyThumb(ClipCard card, Bitmap image)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ApplyThumb(card, image))); } catch { /* window is closing */ }
            return;
        }
        if (ReferenceEquals(card.ThumbnailImage, image)) return;
        card.ThumbnailImage = image;
        card.HasThumbRequest = true;
        card.Version++;
        _grid.CardContentChanged(card);
    }

    // ------------------------------------------------------------------ Hover preview

    private void OnCardHoverStart(ClipCard card)
    {
        if (_grid.IsScrolling || _grid.SelectionMode || _grid.SelectedIndices.Count > 0) return;
        if (card.Clip.VideoTracks <= 0) return;
        _cueCard = card;
        _previewCue.Stop();
        _previewCue.Interval = Math.Clamp(_host.Settings.PreviewHoverDelayMs, 50, 2000);
        _previewCue.Start();
    }

    private void OnCardHoverEnd(int index)
    {
        if (_cueCard != null && _cueCard.Index == index) { _previewCue.Stop(); _cueCard = null; }
        if (_previewCard != null && _previewCard.Index == index) StopPreview();
    }

    private void StartPreview(ClipCard card)
    {
        if (card.Clip.VideoTracks <= 0) return;
        string ff = _host.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ff) || !File.Exists(ff)) return;
        var source = ClipSourceResolver.Resolve(_host.Settings, card.Clip, _host.CloudIndex.BaseUrl);
        if (!source.IsAvailable) return;
        // Hover previews only use local or cached files (no bearer token on an FFmpeg command line); cloud-only
        // clips are downloaded into the playback cache when opened in the viewer.
        if (source.IsRemote) return;
        StopPreview();
        try
        {
            double volume = Math.Clamp(_host.Settings.PreviewSoundVolume / 100.0, 0, 1);
            bool sound = _host.Settings.PreviewSoundEnabled && volume > 0;
            // With sound: ClipStudio masters play their mix (track 0), Medal multi-track clips are mixed completely.
            List<AudioMixStem>? stems = sound ? MediaCommands.BuildPreviewStems(card.Clip, volume) : null;
            var p = new FfmpegMediaPlayer(ff, source.Input, 0, 384, 216, 24, loop: true, audioEnabled: sound && stems is { Count: > 0 }, card.Clip.DurationSeconds, stems, source.Headers);
            _previewPlayer = p;
            _previewCard = card;
            _grid.ShowPreview(card, p);
            p.Play(Math.Min(0.4, Math.Max(0, card.Clip.DurationSeconds * 0.1)));
            _previewTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Warn("Hover preview failed", ex);
            StopPreview();
        }
    }

    private void StopPreview()
    {
        _previewCue.Stop();
        _cueCard = null;
        _previewTimer.Stop();
        var p = _previewPlayer;
        _previewPlayer = null;
        var card = _previewCard;
        _previewCard = null;
        if (p != null)
        {
            try { p.Dispose(); } catch { /* ignore */ }
        }
        if (card != null && _grid != null && !_grid.IsDisposed) _grid.HidePreview();
    }

    // ------------------------------------------------------------------ Actions

    private void ToggleSelectionMode()
    {
        if (_batchBusy) return;
        StopPreview();
        _grid.SetSelectionMode(!_grid.SelectionMode);
    }

    private void UpdateSelectionUi()
    {
        if (IsDisposed || _grid == null || _grid.IsDisposed || _batchPanel == null) return;
        bool mode = _grid.SelectionMode;
        int count = _grid.SelectedIndices.Count;
        bool batch = count > 0;
        _selectButton.Text = mode ? "Done" : "Select";
        _selectButton.Icon = mode ? AppIcon.Check : AppIcon.Check;
        _selectButton.Style = mode ? ButtonStyle.Primary : ButtonStyle.Dark;
        _selectButton.AccentOverride = mode ? Theme.Accent : null;
        _selectButton.Invalidate();
        _batchPanel.Visible = batch;
        Control[] filters = [_sourceBox, _titleBox, _monitorBox, _presenceBox, _deviceBox, _categoryBox, _visibilityBox, _sortBox];
        foreach (var f in filters) if (f != null && f.Visible == batch) f.Visible = !batch;
        if (batch) _batchLabel.Text = $"{count} selected";
        bool en = !_batchBusy;
        foreach (var b in new[] { _batchAllButton, _batchOrganizeButton, _batchHideButton, _batchShowButton, _batchDeleteButton, _batchCancelButton })
            if (b != null && !b.IsDisposed) b.Enabled = en;
        Invalidate();
    }

    private void SetBatchBusy(bool busy, string? label = null)
    {
        _batchBusy = busy;
        if (label != null && _batchLabel != null && !_batchLabel.IsDisposed) _batchLabel.Text = label;
        UpdateSelectionUi();
    }

    private List<LibraryClip> SelectedClips()
    {
        var selected = _grid.SelectedIndices;
        if (selected.Count == 0) return [];
        return selected.Where(i => i >= 0 && i < _filteredClips.Count).OrderBy(i => i).Select(i => _filteredClips[i]).ToList();
    }

    private (List<string> Categories, List<string> Tags) KnownOrganization()
    {
        var categories = _allClips.Select(c => c.Category).Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
        var tags = _allClips.SelectMany(c => ClipOrganization.SplitTags(c.Tags))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        return (categories, tags);
    }

    private async Task OrganizeClipAsync(LibraryClip clip)
    {
        StopPreview();
        if (!clip.IsLocal || clip.IsCloudOnly)
        {
            _host.SetToast("Organize (category, tags, visibility) is available for local clips.", ToastKind.Warning, 4);
            return;
        }
        var (categories, tags) = KnownOrganization();
        using var dlg = new OrganizeClipDialog(_host, clip, categories, tags);
        if (dlg.ShowDialog(FindForm() ?? (IWin32Window)_host) != DialogResult.OK) return;
        _host.SetToast("Saving category, tags and visibility …", ToastKind.Info, 4);
        try
        {
            var updated = await _host.Library.UpdateClipMetadataAsync(clip, dlg.Category, dlg.Tags, dlg.Hidden);
            ReloadFromLibrary(force: true);
            _host.SettingsPageControl?.UpdateStorageInfo();
            _host.SetToast(updated.Hidden
                ? "Saved – clip hidden from the gallery (Library → Visibility → “Hidden clips”)."
                : "Category and tags saved.", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Warn("Organizing clip failed", ex);
            _host.SetToast("Could not save category/tags: " + ex.Message, ToastKind.Error, 6);
        }
    }

    private async Task BatchOrganizeSelectedAsync()
    {
        if (_batchBusy) return;
        var targets = SelectedClips().Where(c => c.IsLocal && !c.IsCloudOnly).ToList();
        if (targets.Count == 0) { _host.SetToast("Select at least one local clip.", ToastKind.Warning, 3.5); return; }
        var (categories, tags) = KnownOrganization();
        using var dlg = new BatchOrganizeClipDialog(_host, targets.Count, categories, tags);
        if (dlg.ShowDialog(FindForm() ?? (IWin32Window)_host) != DialogResult.OK) return;
        if (!dlg.ChangesCategory && !dlg.ChangesTags && !dlg.ChangesVisibility) return;
        StopPreview();
        SetBatchBusy(true, $"Updating {targets.Count} clip(s)…");
        int done = 0, changed = 0;
        string? error = null;
        try
        {
            foreach (var clip in targets)
            {
                if (IsDisposed) return;
                _batchLabel.Text = $"Updating {done + 1}/{targets.Count}…";
                string category = clip.Category;
                if (dlg.CategoryMode == 1) category = dlg.Category;
                else if (dlg.CategoryMode == 2) category = string.Empty;
                string tagsValue = clip.Tags;
                var existing = ClipOrganization.SplitTags(tagsValue);
                switch (dlg.TagsMode)
                {
                    case 0: // add
                        if (dlg.Tags.Length > 0)
                            tagsValue = ClipOrganization.NormalizeTags(string.Join(", ", existing.Concat(ClipOrganization.SplitTags(dlg.Tags))));
                        break;
                    case 1: // replace
                        tagsValue = dlg.Tags;
                        break;
                    case 2: // remove
                        var remove = new HashSet<string>(ClipOrganization.SplitTags(dlg.Tags), StringComparer.OrdinalIgnoreCase);
                        tagsValue = ClipOrganization.NormalizeTags(string.Join(", ", existing.Where(t => !remove.Contains(t))));
                        break;
                    case 3: // clear
                        tagsValue = string.Empty;
                        break;
                }
                bool hidden = dlg.VisibilityMode == 1 ? true : dlg.VisibilityMode == 2 ? false : clip.Hidden;
                if (string.Equals(category, clip.Category, StringComparison.Ordinal) &&
                    string.Equals(tagsValue, clip.Tags, StringComparison.Ordinal) && hidden == clip.Hidden)
                {
                    done++;
                    continue;
                }
                await _host.Library.UpdateClipMetadataAsync(clip, category, tagsValue, hidden);
                changed++;
                done++;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Batch organize failed", ex);
            error = ex.Message;
        }
        finally
        {
            _batchBusy = false;
            if (!IsDisposed)
            {
                ReloadFromLibrary(force: true);
                _host.SettingsPageControl?.UpdateStorageInfo();
                UpdateSelectionUi();
                _host.SetToast(error == null ? $"{changed} clip(s) updated." : $"Updated {changed} clip(s), then failed: {error}",
                    error == null ? ToastKind.Info : ToastKind.Warning, 4.5);
            }
        }
    }

    private async Task BatchSetVisibilityAsync(bool hidden)
    {
        if (_batchBusy) return;
        var targets = SelectedClips().Where(c => c.IsLocal && !c.IsCloudOnly).ToList();
        if (targets.Count == 0) { _host.SetToast("Select at least one local clip.", ToastKind.Warning, 3.5); return; }
        StopPreview();
        SetBatchBusy(true, hidden ? $"Hiding {targets.Count} clip(s)…" : $"Showing {targets.Count} clip(s)…");
        int done = 0, changed = 0;
        string? error = null;
        try
        {
            foreach (var clip in targets)
            {
                if (IsDisposed) return;
                _batchLabel.Text = $"{(hidden ? "Hiding" : "Showing")} {done + 1}/{targets.Count}…";
                if (clip.Hidden != hidden)
                {
                    await _host.Library.UpdateClipMetadataAsync(clip, clip.Category, clip.Tags, hidden);
                    changed++;
                }
                done++;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Batch visibility update failed", ex);
            error = ex.Message;
        }
        finally
        {
            _batchBusy = false;
            if (!IsDisposed)
            {
                ReloadFromLibrary(force: true);
                _host.SettingsPageControl?.UpdateStorageInfo();
                UpdateSelectionUi();
                _host.SetToast(error == null
                    ? (changed == 0 ? $"All selected clips are already {(hidden ? "hidden" : "visible")}." : $"{changed} clip(s) {(hidden ? "hidden" : "visible")}.")
                    : $"Updated {changed} clip(s), then failed: {error}", error == null ? ToastKind.Info : ToastKind.Warning, 4);
            }
        }
    }

    private async Task BatchDeleteSelectedAsync()
    {
        if (_batchBusy) return;
        var selected = SelectedClips();
        var locals = selected.Where(c => c.IsLocal && !c.IsCloudOnly).ToList();
        int skipped = selected.Count - locals.Count;
        if (locals.Count == 0) { _host.SetToast("No local clips selected (cloud-only clips are not deleted here).", ToastKind.Warning, 4); return; }
        string msg = $"Move {locals.Count} local clip(s) to the Recycle Bin?\n\nThe original MKV files are moved to the Windows Recycle Bin. Cloud copies stay available." +
                     (skipped > 0 ? $"\n{skipped} cloud-only clip(s) are not deleted here." : string.Empty);
        if (MessageBox.Show(FindForm() ?? (IWin32Window)_host, msg, "Delete clips", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        StopPreview();
        SetBatchBusy(true, "Moving clips to the Recycle Bin…");
        int removed = 0;
        try
        {
            foreach (var clip in locals)
            {
                if (_host.Library.DeleteLocalClip(clip.Id, toRecycleBin: true))
                {
                    removed++;
                    CloudPlaybackCache.Remove(AppPaths.DataDir, clip.Id);
                }
                _batchLabel.Text = $"Moving {removed}/{locals.Count}…";
            }
        }
        catch (Exception ex) { Log.Warn("Batch delete failed", ex); }
        _batchBusy = false;
        if (IsDisposed) return;
        _host.ReloadMergedUi();
        _host.SettingsPageControl?.UpdateStorageInfo();
        _host.UpdateFreeSpace();
        UpdateSelectionUi();
        _host.SetToast($"{removed} clip(s) moved to the Recycle Bin.", ToastKind.Info, 4);
        await Task.CompletedTask;
    }

    private void OpenViewer(LibraryClip clip)
    {
        StopPreview();
        if (!clip.IsLocal && !clip.IsCloud)
        {
            _host.SetToast("Clip file not found – please refresh the library.", ToastKind.Warning, 4);
            ReloadFromLibrary();
            return;
        }
        using (var viewer = new ClipViewerForm(_host, clip))
        {
            viewer.ShowDialog(this);
        }
        ReloadFromLibrary();
        _ = SyncAsync(false);
        _host.SettingsPageControl?.UpdateStorageInfo();
        _host.UpdateFreeSpace();
        _ = _host.RefreshCloudAsync(false);
    }

    /// <summary>Applies an inline card rename immediately (no dialog) – MKV tag/file name and cloud copy are updated.</summary>
    private async Task CommitRenameAsync(LibraryClip clip, string newTitle)
    {
        StopPreview();
        newTitle = newTitle.Trim();
        if (newTitle.Length == 0) return;
        bool cloudOnly = clip.IsCloudOnly;
        _host.SetToast(cloudOnly ? "Renaming clip in the cloud …" : "Updating title (MKV tag + file name) …", ToastKind.Info, 4);
        try
        {
            var updated = await _host.RenameClipAsync(clip, newTitle);
            ReloadFromLibrary();
            if (updated != null)
                _host.SetToast(cloudOnly ? "Rename queued for the cloud copy." : $"Title changed: {ClipTitles.DisplayTitle(updated)}", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Error("Renaming failed", ex);
            _host.SetToast("Renaming failed: " + ex.Message, ToastKind.Error, 7);
        }
    }

    private void OpenClipInExplorer(LibraryClip clip)
    {
        if (!clip.IsLocal || string.IsNullOrEmpty(clip.FilePath) || !File.Exists(clip.FilePath))
        {
            _host.SetToast("Clip is only in the cloud – save it to this PC first.", ToastKind.Warning, 4);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{clip.FilePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Explorer could not be opened", ex);
            _host.SetToast("Folder could not be opened: " + ex.Message, ToastKind.Warning, 4);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            _searchBox.FocusInput();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ Layout / painting

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_searchBox is null || _refreshButton is null || _selectButton is null || _batchPanel is null || _viewBox is null || _countLabel is null || _grid is null || _emptyLabel is null ||
            _sourceBox is null || _titleBox is null || _monitorBox is null || _presenceBox is null || _deviceBox is null || _categoryBox is null || _visibilityBox is null || _sortBox is null) return;
        int pad = Theme.S(this, 16);
        int top = Theme.S(this, 8);
        int h = Theme.S(this, 34);
        int searchW = Math.Min(Theme.S(this, 360), Math.Max(Theme.S(this, 220), Width / 3));
        _searchBox.Bounds = new Rectangle(pad, top, searchW, h);
        int countX = _searchBox.Right + Theme.S(this, 14);
        int rx = Width - pad;
        _refreshButton.Bounds = new Rectangle(rx - Theme.S(this, 112), top, Theme.S(this, 112), h);
        int btnGap = Theme.S(this, 8), viewW = Theme.S(this, 178), selectW = Theme.S(this, 96);
        _viewBox.Bounds = new Rectangle(_refreshButton.Left - btnGap - viewW, top, viewW, h);
        _selectButton.Bounds = new Rectangle(_viewBox.Left - btnGap - selectW, top, selectW, h);
        _countLabel.Bounds = new Rectangle(countX, top, Math.Max(Theme.S(this, 40), _selectButton.Left - Theme.S(this, 10) - countX), h);

        int fy = top + h + Theme.S(this, 12);
        int labelH = Theme.S(this, 14);
        int fh = Theme.S(this, 30);
        int gap = Theme.S(this, 10);
        int avail = Width - pad * 2;
        int colW = Math.Max(Theme.S(this, 78), (avail - gap * 7) / 8);
        var filters = new (DropdownBox Box, string Label)[]
        {
            (_sourceBox, "Source"), (_titleBox, "Titles"), (_monitorBox, "Monitor"),
            (_presenceBox, "Presence"), (_deviceBox, "Device"), (_categoryBox, "Category"),
            (_visibilityBox, "Visibility"), (_sortBox, "Sort")
        };
        _filterLabels.Clear();
        int x = pad;
        foreach (var (box, label) in filters)
        {
            box.Bounds = new Rectangle(x, fy + labelH + Theme.S(this, 2), colW, fh);
            _filterLabels.Add((label, x, colW));
            x += colW + gap;
        }

        int filterRowH = labelH + Theme.S(this, 2) + fh;
        _batchPanel.Bounds = new Rectangle(pad, fy, avail, filterRowH);
        int batchBtnH = Theme.S(this, 32), batchBtnY = Math.Max(0, (filterRowH - batchBtnH) / 2);
        int bx = Theme.S(this, 2);
        _batchLabel.Bounds = new Rectangle(bx, 0, Theme.S(this, 112), filterRowH);
        bx += Theme.S(this, 116);
        void PlaceBatch(FlatButton b, int logicalW)
        {
            int w = Theme.S(this, logicalW);
            b.Bounds = new Rectangle(bx, batchBtnY, w, batchBtnH);
            bx += w + Theme.S(this, 8);
        }
        PlaceBatch(_batchAllButton, 70);
        PlaceBatch(_batchOrganizeButton, 152);
        PlaceBatch(_batchHideButton, 80);
        PlaceBatch(_batchShowButton, 80);
        PlaceBatch(_batchDeleteButton, 88);
        PlaceBatch(_batchCancelButton, 86);

        int gridTop = fy + filterRowH + Theme.S(this, 10);
        _grid.Bounds = new Rectangle(pad, gridTop, Width - pad * 2, Math.Max(Theme.S(this, 120), Height - gridTop - Theme.S(this, 6)));
        _emptyLabel.Bounds = _grid.Bounds;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_sourceBox is null || _filterLabels.Count == 0 || (_batchPanel != null && _batchPanel.Visible)) return;
        foreach (var (label, x, w) in _filterLabels)
        {
            TextRenderer.DrawText(e.Graphics, label, Theme.FontTiny, new Rectangle(x + Theme.S(this, 1), _sourceBox.Top - Theme.S(this, 15), w, Theme.S(this, 14)), Theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopPreview();
            _previewCue.Dispose();
            _previewTimer.Dispose();
            _searchDebounce.Dispose();
            _thumbGate.Dispose();
            foreach (var bmp in _thumbCache.Values) { try { bmp.Dispose(); } catch { /* ignore */ } }
            _thumbCache.Clear();
            foreach (var bmp in _retiredThumbs) { try { bmp.Dispose(); } catch { /* ignore */ } }
            _retiredThumbs.Clear();
        }
        base.Dispose(disposing);
    }
}
