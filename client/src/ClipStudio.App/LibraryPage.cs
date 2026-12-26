using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// Bibliothek als Karten-Raster (wie Medal): Vorschaubilder, Hover-Vorschau (stumm, per Musiknote umschaltbar),
/// Klick öffnet den In-App-Viewer. Stift-Icon = direkt umbenennen. Suche + Filter + Sortierung.
/// </summary>
internal sealed class LibraryPage : Panel
{
    private const int PageSize = 30;
    private const int ThumbCacheLimit = 320;

    private sealed class ClipCard : Control
    {
        private readonly FlatButton _noteButton;
        private readonly FlatButton _renameButton;
        private readonly FlatButton _folderButton;
        private readonly FlatButton _pinButton;
        private readonly ToolTip? _tips;
        private Image? _thumb;
        private bool _ownsThumb;
        private bool _hoverCard;
        private bool _opening;
        private bool _previewSoundOn;

        public LibraryClip Clip { get; }
        public VideoSurface Surface { get; }
        public Image? ThumbnailImage => _thumb;
        public bool HasThumbRequest { get; set; }
        public bool IsHovered => _hoverCard || ClientRectangle.Contains(PointToClient(Cursor.Position));
        public bool Previewing { get; set; }

        public event EventHandler? OpenRequested, RenameRequested, FolderRequested, PinRequested, HoverStart, HoverEnd, PreviewSoundToggleRequested;

        public ClipCard(LibraryClip clip, ToolTip? tips)
        {
            Clip = clip;
            _tips = tips;
            BackColor = Theme.Bg;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            Surface = new VideoSurface { CornerRadius = 10, Enabled = false, Visible = false, BackColor = Theme.Card, FillColor = Theme.WaveBg, PlaceholderTitle = "" };
            Controls.Add(Surface);

            // Fußzeile: Musiknote = Vorschau-Ton an/aus, Stift = Umbenennen, Ordner = im Explorer zeigen
            _noteButton = MakeIconButton(AppIcon.MusicNote);
            _noteButton.Click += (_, _) => PreviewSoundToggleRequested?.Invoke(this, EventArgs.Empty);
            _renameButton = MakeIconButton(AppIcon.Pencil);
            _renameButton.Click += (_, _) => RenameRequested?.Invoke(this, EventArgs.Empty);
            _folderButton = MakeIconButton(AppIcon.Folder);
            _folderButton.Click += (_, _) => FolderRequested?.Invoke(this, EventArgs.Empty);
            _pinButton = MakeIconButton(AppIcon.Check);
            _pinButton.Click += (_, _) => PinRequested?.Invoke(this, EventArgs.Empty);
            Controls.Add(_noteButton);
            Controls.Add(_renameButton);
            Controls.Add(_folderButton);
            Controls.Add(_pinButton);
            SetPinState(clip.Pinned, clip.IsCloudOnly);

            if (tips != null)
            {
                string where = clip.IsCloudOnly ? "Cloud only" : string.IsNullOrEmpty(clip.FilePath) ? "Cloud" : clip.FilePath;
                string tip = $"{ClipTitles.DisplayTitle(clip)}\n{UiFormat.ClipMeta(clip)}\n{CloudLibraryState.DescribePresence(clip)}\n{where}\nClick to open the viewer";
                if (!string.IsNullOrWhiteSpace(clip.DeviceName)) tip += $"\nDevice: {clip.DeviceName}";
                if (!string.IsNullOrWhiteSpace(clip.OriginalFileName)) tip += $"\nMedal original: {clip.OriginalFileName}";
                tips.SetToolTip(this, tip);
                tips.SetToolTip(_noteButton, "Preview sound on/off (hover previews play audio when on)");
                tips.SetToolTip(_renameButton, "Rename clip (updates MKV tag/name and the cloud copy)");
                tips.SetToolTip(_folderButton, "Show clip in Explorer");
                tips.SetToolTip(_pinButton, clip.IsCloudOnly ? "Save to this PC (download from cloud and pin)" : "Pin: keep on this PC (never evicted by the retention policy)");
            }
        }

        public void SetPinState(bool pinned, bool cloudOnly)
        {
            if (_pinButton.IsDisposed) return;
            _pinButton.ForegroundOverride = pinned ? Theme.Accent : (cloudOnly ? Theme.Purple : Theme.TextDim);
            _pinButton.Invalidate();
        }

        private static FlatButton MakeIconButton(AppIcon icon) => new()
        {
            Style = ButtonStyle.Ghost, Icon = icon, IconSize = 14, Radius = 8, BackColor = Theme.Card, TabStop = false
        };

        public void SetPreviewSoundState(bool on)
        {
            _previewSoundOn = on;
            if (_noteButton.IsDisposed) return;
            // Klar sichtbarer Zustand: gefüllte Akzent-Schaltfläche mit Note = Ton AN, dunkle Schaltfläche mit
            // durchgestrichener Note = Ton AUS.
            _noteButton.Style = on ? ButtonStyle.Primary : ButtonStyle.Dark;
            _noteButton.AccentOverride = on ? Theme.Accent : null;
            _noteButton.ForegroundOverride = on ? Theme.OnAccent : Theme.TextMuted;
            _noteButton.Icon = on ? AppIcon.MusicNote : AppIcon.MusicNoteOff;
            _noteButton.Invalidate();
            _tips?.SetToolTip(_noteButton, on
                ? "Preview sound is ON – hover previews play audio (click to mute)"
                : "Preview sound is OFF – hover previews are muted (click to turn sound on)");
            Invalidate();
        }

        public void SetThumbnail(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Invalidate(); return; }
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var img = Image.FromStream(fs);
                if (_ownsThumb) _thumb?.Dispose();
                _thumb = new Bitmap(img);
                _ownsThumb = true;
                Invalidate();
            }
            catch (Exception ex) { Log.Warn("Thumbnail could not be loaded: " + path, ex); }
        }

        /// <summary>Uses a shared, cached thumbnail bitmap (owned by the library's thumbnail cache, not by the card).</summary>
        public void SetThumbnailImage(Image image)
        {
            if (ReferenceEquals(_thumb, image)) { Invalidate(); return; }
            if (_ownsThumb) _thumb?.Dispose();
            _thumb = image;
            _ownsThumb = false;
            Invalidate();
        }

        private int Pad => Theme.S(this, 6);
        private Rectangle ImageRect
        {
            get
            {
                int w = Math.Max(20, Width - Pad * 2);
                int h = (int)Math.Round(w * 9.0 / 16.0);
                return new Rectangle(Pad, Pad, w, h);
            }
        }

        public int CardHeightForWidth(int width)
        {
            int imgW = Math.Max(20, width - Theme.S(this, 12));
            int imgH = (int)Math.Round(imgW * 9.0 / 16.0);
            return Theme.S(this, 6) + imgH + Theme.S(this, 8) + Theme.S(this, 22) + Theme.S(this, 2) + Theme.S(this, 17) + Theme.S(this, 17) + Theme.S(this, 8) + Theme.S(this, 28) + Theme.S(this, 8);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Surface is null || _renameButton is null || _folderButton is null || _noteButton is null || _pinButton is null) return;
            Surface.Bounds = ImageRect;
            int b = Theme.S(this, 28), gap = Theme.S(this, 2);
            int y = Height - Theme.S(this, 8) - b - Theme.S(this, 5);
            int x = Width - Pad - b;
            _folderButton.Bounds = new Rectangle(x, y, b, b); x -= b + gap;
            _renameButton.Bounds = new Rectangle(x, y, b, b); x -= b + gap;
            _pinButton.Bounds = new Rectangle(x, y, b, b); x -= b + gap;
            _noteButton.Bounds = new Rectangle(x, y, b, b);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hoverCard = true;
            Invalidate();
            HoverStart?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverCard = false;
            Invalidate();
            HoverEnd?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || _opening) return;
            if (!ClientRectangle.Contains(e.Location)) return;
            if (Surface.Visible) HoverEnd?.Invoke(this, EventArgs.Empty);
            _opening = true;
            try { OpenRequested?.Invoke(this, EventArgs.Empty); }
            finally { _opening = false; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var card = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float radius = Theme.S(this, 14);
            bool hot = _hoverCard || IsHovered;
            using (var path = Theme.RoundRect(card, radius))
            {
                using var fill = new SolidBrush(Theme.Card);
                g.FillPath(fill, path);
                using var pen = new Pen(hot ? Theme.Alpha(Theme.Accent, 130) : Theme.Border, 1f);
                g.DrawPath(pen, path);
            }

            var img = ImageRect;
            var imgF = new RectangleF(img.X, img.Y, img.Width, img.Height);
            using (var clipPath = Theme.RoundRect(imgF, Theme.S(this, 10)))
            {
                var state = g.Save();
                g.SetClip(clipPath, CombineMode.Intersect);
                if (_thumb != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(_thumb, imgF);
                    using var veil = new LinearGradientBrush(new RectangleF(img.X, img.Bottom - img.Height * 0.28f, img.Width, img.Height * 0.28f), Color.Transparent, Color.FromArgb(110, 0, 0, 0), LinearGradientMode.Vertical);
                    g.FillRectangle(veil, img.X, img.Bottom - img.Height * 0.28f, img.Width, img.Height * 0.28f);
                }
                else
                {
                    using var bg = new SolidBrush(Theme.WaveBg);
                    g.FillRectangle(bg, imgF);
                    if (!Surface.Visible)
                    {
                        float ic = Theme.F(this, 26f);
                        Color icc = Clip.VideoTracks > 0 ? Theme.Alpha(Theme.Accent, hot ? 200 : 120) : Theme.Alpha(Theme.TextMuted, 110);
                        Theme.DrawIcon(g, Clip.VideoTracks > 0 ? AppIcon.Waveform : AppIcon.MusicNote, new RectangleF(img.X + (img.Width - ic) / 2f, img.Y + (img.Height - ic) / 2f, ic, ic), icc);
                    }
                }
                g.Restore(state);
            }

            // Presence-Badges oben links im Bild (This PC / Cloud / Uploading / Only on this PC / Removed from cloud)
            if (!Surface.Visible || !Previewing) DrawPresenceBadges(g, img);

            // Dauer-Badge unten rechts im Bild
            if (!Surface.Visible || !Previewing)
            {
                string dur = CompactDuration(Clip.DurationSeconds);
                var ts = TextRenderer.MeasureText(dur, Theme.FontTiny, new Size(400, 40), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int bw = ts.Width + Theme.S(this, 14), bh = Theme.S(this, 19);
                var badge = new RectangleF(img.Right - Theme.S(this, 8) - bw, img.Bottom - Theme.S(this, 8) - bh, bw, bh);
                Theme.FillRound(g, Color.FromArgb(175, 5, 8, 12), badge, Theme.S(this, 6));
                TextRenderer.DrawText(g, dur, Theme.FontTiny, Rectangle.Round(badge), Color.White, Theme.CenterCenter);
            }

            // Texte
            int tx = Theme.S(this, 12), tw = Math.Max(20, Width - Theme.S(this, 24));
            int y = img.Bottom + Theme.S(this, 8);
            bool untitled = ClipTitles.IsUntitled(Clip);
            string title = ClipTitles.DisplayTitle(Clip);
            if (untitled && ClipTitles.SplitMonitors(Clip.Monitors).Length > 0) title += "  ·  " + ClipTitles.AutoTitle(Clip.Monitors);
            TextRenderer.DrawText(g, title, Theme.FontButton, new Rectangle(tx, y, tw, Theme.S(this, 22)), untitled ? Theme.TextMuted : Theme.Text, Theme.LeftCenter);
            y += Theme.S(this, 22) + Theme.S(this, 2);

            Color src = Clip.Source switch { "medal" => Theme.Purple, "external" => Theme.Blue, _ => Theme.Accent };
            float dot = Theme.F(this, 5f);
            using (var db = new SolidBrush(src)) g.FillEllipse(db, tx, y + (Theme.S(this, 17) - dot) / 2f, dot, dot);
            string meta1 = Clip.SourceLabel + "  ·  " + UiFormat.ClipTitle(Clip.RecordedAtLocal);
            TextRenderer.DrawText(g, meta1, Theme.FontTiny, new Rectangle(tx + Theme.S(this, 11), y, tw - Theme.S(this, 11), Theme.S(this, 17)), Theme.TextMuted, Theme.LeftCenter);
            y += Theme.S(this, 17);
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(Clip.ResolutionLabel)) parts.Add(Clip.ResolutionLabel);
            parts.Add(UiFormat.DurationShort(Clip.DurationSeconds));
            parts.Add(UiFormat.FileSize(Clip.SizeBytes));
            TextRenderer.DrawText(g, string.Join("  ·  ", parts), Theme.FontTiny, new Rectangle(tx, y, tw, Theme.S(this, 17)), Theme.TextDim, Theme.LeftCenter);

            // Fußzeile: Hover-Hinweis bzw. dauerhaft sichtbarer Vorschau-Ton-Zustand (AN/AUS)
            int fy = Height - Theme.S(this, 8) - Theme.S(this, 28);
            string footText = hot ? "Click to open" : (_previewSoundOn ? "Sound on" : "Sound off");
            Color footColor = hot || _previewSoundOn ? Theme.Accent : Theme.TextDim;
            TextRenderer.DrawText(g, footText, Theme.FontTiny, new Rectangle(tx, fy, Math.Max(10, _noteButton.Left - tx - Theme.S(this, 6)), Theme.S(this, 28)), footColor, Theme.LeftCenter);
        }

        private void DrawPresenceBadges(Graphics g, Rectangle img)
        {
            var badges = new List<(string Text, Color Color)>();
            if (Clip.IsCloudOnly)
            {
                badges.Add(("Cloud only", Theme.Purple));
                if (Clip.PendingUpload) badges.Add((Clip.PendingState ?? "Uploading…", Theme.Amber));
            }
            else
            {
                bool renaming = !string.IsNullOrEmpty(Clip.PendingState) && Clip.PendingState.StartsWith("Renaming", StringComparison.OrdinalIgnoreCase);
                if (Clip.IsCloud)
                {
                    badges.Add(("This PC", Theme.Accent));
                    badges.Add(("Cloud", Theme.Purple));
                }
                else if (Clip.CloudTombstone)
                {
                    badges.Add(("This PC", Theme.Accent));
                    badges.Add(("Removed from cloud", Theme.Red));
                }
                else if (Clip.PendingUpload || renaming)
                {
                    badges.Add(("This PC", Theme.Accent));
                }
                else
                {
                    badges.Add(("Only on this PC", Theme.TextMuted));
                }
                if (Clip.PendingUpload) badges.Add((Clip.PendingState ?? "Uploading…", Theme.Amber));
            }
            if (!Clip.PendingUpload && !string.IsNullOrEmpty(Clip.PendingState) && Clip.PendingState.StartsWith("Renaming", StringComparison.OrdinalIgnoreCase))
                badges.Add((Clip.PendingState, Theme.Amber));
            if (badges.Count == 0) return;

            int x = img.X + Theme.S(this, 6);
            int y = img.Y + Theme.S(this, 6);
            int maxX = img.Right - Theme.S(this, 6);
            foreach (var (text, color) in badges)
            {
                var size = TextRenderer.MeasureText(text, Theme.FontTiny, new Size(400, 40), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int w = size.Width + Theme.S(this, 18), h = Theme.S(this, 17);
                if (x + w > maxX) break;
                var rect = new RectangleF(x, y, w, h);
                Theme.FillRound(g, Color.FromArgb(190, 5, 8, 12), rect, Theme.S(this, 6));
                float dot = Theme.F(this, 4.5f);
                using (var db = new SolidBrush(color)) g.FillEllipse(db, x + Theme.S(this, 5), y + (h - dot) / 2f, dot, dot);
                TextRenderer.DrawText(g, text, Theme.FontTiny, new Rectangle(x + Theme.S(this, 12), y, w - Theme.S(this, 12), h), color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                x += w + Theme.S(this, 4);
            }
        }

        private static string CompactDuration(double seconds)
        {
            long t = Math.Max(0, (long)Math.Round(seconds));
            return t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60}:{t % 60:00}";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_ownsThumb) _thumb?.Dispose();
                _thumb = null;
            }
            base.Dispose(disposing);
        }
    }

    private readonly MainForm _host;
    private readonly TextBox _searchBox;
    private readonly DropdownBox _sourceBox, _titleBox, _monitorBox, _presenceBox, _deviceBox, _sortBox;
    private readonly FlatButton _refreshButton;
    private readonly FlatButton _rebuildButton;
    private readonly FlatButton _soundButton;
    private readonly Label _countLabel;
    private readonly FlowLayoutPanel _grid;
    private readonly Label _emptyLabel;
    private readonly ToolTip _tips;
    private readonly List<(string Label, int X, int Width)> _filterLabels = [];

    private List<LibraryClip> _allClips = [];
    private List<LibraryClip> _filteredClips = [];
    private int _renderedCount;
    private string _librarySignature = string.Empty;
    private DateTime _lastAutoSyncUtc = DateTime.MinValue;
    private readonly Dictionary<string, Bitmap> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _thumbOrder = new();
    private readonly List<Bitmap> _retiredThumbs = [];
    private readonly System.Windows.Forms.Timer _searchDebounce = new() { Interval = 180 };
    private readonly List<string> _monitorValues = ["all"];
    private readonly List<string> _presenceValues = ["all", "local", "cloudOnly", "notInCloud", "both"];
    private readonly List<string> _deviceValues = ["all"];
    private bool _syncing, _busy, _loadingMonitorOptions;

    // Hover-Vorschau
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
        _tips = new ToolTip { AutoPopDelay = 10000, InitialDelay = 350, ShowAlways = true };

        _searchBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.FontBase, PlaceholderText = "Search: title, monitor, source, date, “untitled” …"
        };
        _searchBox.TextChanged += (_, _) => { _searchDebounce.Stop(); _searchDebounce.Start(); };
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
        _sortBox = MakeFilterBox(["Newest first", "Oldest first", "Title A–Z", "Largest first", "Longest first"]);
        _sortBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        Controls.AddRange([_sourceBox, _titleBox, _monitorBox, _presenceBox, _deviceBox, _sortBox]);

        _refreshButton = new FlatButton { Text = "Refresh", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _refreshButton.Click += async (_, _) => await SyncAsync(true);
        Controls.Add(_refreshButton);

        _rebuildButton = new FlatButton { Text = "Rebuild index from MKVs", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _rebuildButton.Click += async (_, _) => await RebuildIndexAsync();
        Controls.Add(_rebuildButton);

        _soundButton = new FlatButton { Text = "Preview sound: off", Icon = AppIcon.MusicNoteOff, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _soundButton.Click += (_, _) => TogglePreviewSound();
        Controls.Add(_soundButton);
        UpdateSoundButton();

        _countLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, Text = "", TextAlign = ContentAlignment.MiddleRight };
        Controls.Add(_countLabel);

        _grid = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoScroll = true,
            BackColor = Theme.Bg, Padding = new Padding(0), TabStop = false
        };
        _grid.Resize += (_, _) => { LayoutCards(); LoadVisibleThumbs(); MaybeLoadMoreCards(); };
        _grid.Scroll += (_, _) => { StopPreview(); LoadVisibleThumbs(); MaybeLoadMoreCards(); };
        _grid.MouseWheel += (_, _) =>
        {
            StopPreview();
            try { BeginInvoke(new Action(() => { LoadVisibleThumbs(); MaybeLoadMoreCards(); })); } catch { /* ignore */ }
        };
        Controls.Add(_grid);

        _emptyLabel = new Label
        {
            BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontTitle, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
            Text = "No clips found.\n\nStart the Clip Buffer and press F9, or import Medal clips.\nThe library is built exclusively from the MKV files in the “clips” folder."
        };
        Controls.Add(_emptyLabel);

        _previewCue.Tick += (_, _) => { _previewCue.Stop(); if (_cueCard != null && !_cueCard.IsDisposed && _cueCard.IsHovered) StartPreview(_cueCard); };
        _previewTimer.Tick += (_, _) => { if (_previewCard != null && _previewPlayer != null) _previewCard.Surface.RefreshFrame(); };
        _ = SyncAsync(false);
    }

    private static DropdownBox MakeFilterBox(string[] items)
    {
        var b = new DropdownBox { BackColor = Theme.Card };
        b.SetItems(items, 0);
        return b;
    }

    public void OnActivated()
    {
        // Kein Neuaufbau beim Tab-Wechsel: Karten, Bilder und Scrollposition bleiben; nur bei Bedarf still syncen.
        RefreshCloudBadges();
        if ((DateTime.UtcNow - _lastAutoSyncUtc).TotalSeconds > 20) _ = SyncAsync(false);
    }

    /// <summary>Startet einen Bibliotheks-Sync im Hintergrund (z. B. nach Datenordner-Wechsel).</summary>
    internal void TriggerSync() => _ = SyncAsync(false);

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) StopPreview();
    }

    // ------------------------------------------------------------------ Daten

    private async Task SyncAsync(bool manual)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            if (string.IsNullOrWhiteSpace(_host.FfprobePath) || !File.Exists(_host.FfprobePath))
            {
                _countLabel.Text = "ffprobe not found – the library cannot be synchronized.";
                if (manual) ReloadFromLibrary(force: true);
                return;
            }
            if (manual) _countLabel.Text = "Synchronizing library with the MKV files …";
            var res = await Task.Run(() => _host.Library.SyncAsync());
            _syncing = false;
            _lastAutoSyncUtc = DateTime.UtcNow;
            // Nur neu aufbauen, wenn sich wirklich etwas geändert hat (lazy, kein Flackern beim Tab-Wechsel/Viewer-Schließen).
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

    private async Task RebuildIndexAsync()
    {
        if (_busy || _syncing) return;
        var r = MessageBox.Show(this, "Rebuild the library index completely from the MKV files?\nThe MKVs themselves remain unchanged.", "Rebuild index", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        _busy = true;
        _rebuildButton.Enabled = false;
        _refreshButton.Enabled = false;
        StopPreview();
        try
        {
            var progress = new Progress<SyncProgress>(p => _countLabel.Text = $"Rebuilding index: {p.Done}/{p.Total} – {p.Current}");
            var res = await Task.Run(() => _host.Library.RebuildAsync(progress));
            _host.SetToast($"Index rebuilt: {res.TotalFiles} MKVs, {res.Errors} errors.", res.Errors > 0 ? ToastKind.Warning : ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Error("Rebuilding the index failed", ex);
            _host.SetToast("Rebuilding the index failed: " + ex.Message, ToastKind.Error, 6);
        }
        finally
        {
            _busy = false;
            _rebuildButton.Enabled = true;
            _refreshButton.Enabled = true;
            ReloadFromLibrary();
        }
    }

    public void ReloadFromLibrary() => ReloadFromLibrary(force: false);

    /// <summary>
    /// Reloads the clip list lazily. When nothing changed (same ids/titles/presence/device), the grid is left untouched
    /// (no flicker, scroll position and thumbnails stay); only real changes rebuild the visible page.
    /// </summary>
    private void ReloadFromLibrary(bool force)
    {
        if (IsDisposed) return;
        List<LibraryClip> merged;
        try { merged = _host.GetMergedLibraryClips(); }
        catch (Exception ex) { Log.Warn("Library could not be read", ex); merged = []; }
        UpdateSoundButton();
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
              .Append(c.FilePath).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Zeigt den Vorschau-Ton-Zustand deutlich sichtbar in der Toolbar (gefüllt = AN, dunkel + durchgestrichene Note = AUS).</summary>
    private void UpdateSoundButton()
    {
        if (_soundButton is null || _soundButton.IsDisposed) return;
        bool on = _host.Settings.PreviewSoundEnabled;
        _soundButton.Text = on ? "Preview sound: on" : "Preview sound: off";
        _soundButton.Icon = on ? AppIcon.MusicNote : AppIcon.MusicNoteOff;
        _soundButton.Style = on ? ButtonStyle.Primary : ButtonStyle.Dark;
        _soundButton.AccentOverride = on ? Theme.Accent : null;
        _soundButton.ForegroundOverride = on ? Theme.OnAccent : Theme.TextMuted;
        _soundButton.Invalidate();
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

    /// <summary>Updates presence/upload badges on existing cards without rebuilding the grid (called on queue progress).</summary>
    public void RefreshCloudBadges()
    {
        if (IsDisposed || _grid is null || _grid.IsDisposed) return;
        foreach (Control c in _grid.Controls)
        {
            if (c is not ClipCard card || card.IsDisposed) continue;
            var st = _host.CloudQueue.GetStatus(card.Clip.Id);
            string? previous = card.Clip.PendingState;
            bool wasPending = card.Clip.PendingUpload;
            card.Clip.PendingUpload = st.Pending;
            card.Clip.PendingState = st.State;
            card.Clip.CloudError = st.Error;
            if (wasPending != st.Pending || previous != st.State) card.Invalidate();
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

    private LibraryQuery BuildQuery() => new()
    {
        Text = _searchBox.Text,
        Source = _sourceBox.SelectedIndex switch { 1 => "clipstudio", 2 => "medal", 3 => "external", _ => "all" },
        TitleKind = _titleBox.SelectedIndex switch { 1 => "untitled", 2 => "named", _ => "all" },
        Monitor = _monitorBox.SelectedIndex >= 0 && _monitorBox.SelectedIndex < _monitorValues.Count ? _monitorValues[_monitorBox.SelectedIndex] : "all",
        Presence = _presenceBox.SelectedIndex >= 0 && _presenceBox.SelectedIndex < _presenceValues.Count ? _presenceValues[_presenceBox.SelectedIndex] : "all",
        Device = _deviceBox.SelectedIndex >= 0 && _deviceBox.SelectedIndex < _deviceValues.Count ? _deviceValues[_deviceBox.SelectedIndex] : "all",
        Sort = _sortBox.SelectedIndex switch { 1 => "oldest", 2 => "title", 3 => "largest", 4 => "longest", _ => "newest" }
    };

    private void ApplyFilter(bool keepScroll = false)
    {
        if (IsDisposed || _grid is null) return;
        StopPreview();
        var query = BuildQuery();
        _filteredClips = query.Apply(_allClips);
        int total = _allClips.Count;
        int untitledCount = _allClips.Count(c => ClipTitles.IsUntitled(c));
        bool filteredActive = query.Text.Trim().Length > 0 || query.Source != "all" || query.TitleKind != "all" || query.Monitor != "all" || query.Presence != "all" || query.Device != "all";
        if (total == 0) _countLabel.Text = "No clips in the library.";
        else
        {
            string left = filteredActive ? $"{_filteredClips.Count} of {total} clips ({untitledCount} untitled)" : $"{total} clips · {untitledCount} untitled";
            if (_host.Settings.Cloud.Enabled) left += $" · {CloudIndexSummary()}";
            _countLabel.Text = left;
        }

        int savedScroll = 0;
        if (keepScroll)
        {
            try { savedScroll = Math.Max(0, -_grid.AutoScrollPosition.Y); } catch { savedScroll = 0; }
        }

        _grid.SuspendLayout();
        foreach (Control c in _grid.Controls.Cast<Control>().ToList()) c.Dispose();
        _grid.Controls.Clear();
        _renderedCount = 0;
        _grid.Visible = _filteredClips.Count > 0;
        _emptyLabel.Visible = _filteredClips.Count == 0;
        if (_filteredClips.Count == 0)
            _emptyLabel.Text = total == 0 && !filteredActive
                ? "No clips yet.\n\nStart the Clip Buffer and press F9, or import Medal clips.\nThe library is built exclusively from the MKV files in the “clips” folder."
                : "No clips match the current search or filters.\n\nTry clearing the search box or choosing “All …” in the filters.";
        _grid.ResumeLayout(false);

        LoadNextBatch();
        if (keepScroll && savedScroll > 0)
        {
            try
            {
                _grid.AutoScrollPosition = new Point(0, savedScroll);
                _grid.PerformLayout();
                _grid.AutoScrollPosition = new Point(0, savedScroll);
            }
            catch { /* ignore */ }
            MaybeLoadMoreCards();
        }
        else
        {
            try { _grid.AutoScrollPosition = Point.Empty; } catch { /* ignore */ }
        }
        LoadVisibleThumbs();
    }

    /// <summary>Creates and adds the next page of cards (lazy loading – only as many as needed).</summary>
    private void LoadNextBatch()
    {
        if (_renderedCount >= _filteredClips.Count) return;
        bool soundOn = _host.Settings.PreviewSoundEnabled;
        int end = Math.Min(_filteredClips.Count, _renderedCount + PageSize);
        _grid.SuspendLayout();
        for (int i = _renderedCount; i < end; i++)
        {
            var clip = _filteredClips[i];
            var card = new ClipCard(clip, _tips);
            card.SetPreviewSoundState(soundOn);
            AttachThumbFromCache(card);
            var captured = clip;
            card.OpenRequested += (_, _) => OpenViewer(captured);
            card.RenameRequested += (_, _) => _ = RenameClipAsync(captured);
            card.FolderRequested += (_, _) => OpenClipInExplorer(captured);
            card.PinRequested += (_, _) => _ = PinClipAsync(captured);
            card.PreviewSoundToggleRequested += (_, _) => TogglePreviewSound();
            card.HoverStart += (_, _) => OnCardHoverStart(card);
            card.HoverEnd += (_, _) => OnCardHoverEnd(card);
            _grid.Controls.Add(card);
        }
        _renderedCount = end;
        _grid.ResumeLayout(true);
        LayoutCards();
        LoadVisibleThumbs();
    }

    /// <summary>Loads the next page when the scroll position approaches the end of the rendered cards.</summary>
    private void MaybeLoadMoreCards()
    {
        if (IsDisposed || _grid is null || !_grid.Visible) return;
        if (_renderedCount >= _filteredClips.Count) return;
        try
        {
            int viewportBottom = _grid.VerticalScroll.Value + _grid.ClientSize.Height;
            int contentBottom = _grid.DisplayRectangle.Height;
            if (viewportBottom + Theme.S(this, 500) >= contentBottom) LoadNextBatch();
        }
        catch { /* ignore */ }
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
            card.SetThumbnailImage(cached);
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
            bool inUse = false;
            foreach (Control c in _grid.Controls)
            {
                if (c is ClipCard card && ReferenceEquals(card.ThumbnailImage, evicted)) { inUse = true; break; }
            }
            // In-use bitmaps stay alive until the library page is disposed; unused ones are released immediately.
            if (inUse) _retiredThumbs.Add(evicted);
            else evicted.Dispose();
        }
    }

    private void LayoutCards()
    {
        if (_grid is null || _grid.Controls.Count == 0) return;
        int gap = Theme.S(this, 12);
        int avail = _grid.ClientSize.Width;
        if (avail < Theme.S(this, 120)) return;
        int minW = Theme.S(this, 236);
        int cols = Math.Max(1, (avail + gap) / (minW + gap));
        int cardW = Math.Max(Theme.S(this, 150), (avail - cols * gap) / cols);
        _grid.SuspendLayout();
        foreach (Control c in _grid.Controls)
        {
            if (c is not ClipCard card) continue;
            int h = card.CardHeightForWidth(cardW);
            if (card.Width != cardW || card.Height != h) card.Size = new Size(cardW, h);
            var m = new Padding(0, 0, gap, gap);
            if (card.Margin != m) card.Margin = m;
        }
        _grid.ResumeLayout(true);
    }

    private string CloudIndexSummary()
    {
        if (!_host.Settings.Cloud.IsConfigured) return "cloud not configured";
        if (!_host.CloudIndex.Online) return "cloud offline";
        return _host.CloudIndex.Clips.Count + " in cloud";
    }

    /// <summary>Lädt Vorschaubilder nur für sichtbare Karten (plus etwas Vorlauf) – wichtig bei großen Bibliotheken.</summary>
    private void LoadVisibleThumbs()
    {
        if (_grid is null || !_grid.Visible) return;
        var view = _grid.ClientRectangle;
        view.Inflate(Theme.S(this, 12), Theme.S(this, 220));
        foreach (Control c in _grid.Controls)
        {
            if (c is not ClipCard card || card.HasThumbRequest || card.IsDisposed) continue;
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
                    if (card.IsDisposed) return;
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
                    if (card.IsDisposed) return;
                    path = await Task.Run(() => ThumbnailService.EnsureAsync(card.Clip, AppPaths.DataDir, _host.FfmpegPath));
                }
                catch { path = null; }
                finally { _thumbGate.Release(); }
            }
        }
        if (path == null) return;
        if (_thumbCache.TryGetValue(path, out var cachedImg) && cachedImg != null) TouchThumbOrder(path);
        ApplyThumb(card, path);
    }

    private void ApplyThumb(ClipCard card, string path)
    {
        if (IsDisposed || card.IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ApplyThumb(card, path))); } catch { /* Fenster wird geschlossen */ }
            return;
        }
        if (!_thumbCache.TryGetValue(path, out var img) || img == null)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var tmp = Image.FromStream(fs);
                img = new Bitmap(tmp);
            }
            catch (Exception ex)
            {
                Log.Warn("Thumbnail could not be loaded: " + path, ex);
                return;
            }
            PutCachedThumb(path, img);
        }
        else
        {
            TouchThumbOrder(path);
        }
        card.SetThumbnailImage(img);
    }

    // ------------------------------------------------------------------ Hover-Vorschau

    private void OnCardHoverStart(ClipCard card)
    {
        if (card.Clip.VideoTracks <= 0) return;
        _cueCard = card;
        _previewCue.Stop();
        _previewCue.Start();
    }

    private void OnCardHoverEnd(ClipCard card)
    {
        if (ReferenceEquals(_cueCard, card)) { _previewCue.Stop(); _cueCard = null; }
        if (ReferenceEquals(_previewCard, card)) StopPreview();
    }

    private void StartPreview(ClipCard card)
    {
        if (card.IsDisposed || card.Clip.VideoTracks <= 0) return;
        string ff = _host.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ff) || !File.Exists(ff)) return;
        var source = ClipSourceResolver.Resolve(_host.Settings, card.Clip, _host.CloudIndex.BaseUrl);
        if (!source.IsAvailable) return;
        // Avoid streaming huge remote clips for hover previews when offline.
        if (source.IsRemote && !_host.CloudIndex.Online) return;
        StopPreview();
        try
        {
            bool sound = _host.Settings.PreviewSoundEnabled;
            // Mit Ton: ClipStudio-Master spielen ihren Mix (Spur 0), Medal-Multi-Track-Clips werden komplett gemischt.
            List<AudioMixStem>? stems = sound ? MediaCommands.BuildPreviewStems(card.Clip, 1.0) : null;
            var p = new FfmpegMediaPlayer(ff, source.Input, 0, 384, 216, 24, loop: true, audioEnabled: sound && stems is { Count: > 0 }, card.Clip.DurationSeconds, stems, source.Headers);
            card.Surface.Player = p;
            card.Surface.Visible = true;
            card.Previewing = true;
            _previewPlayer = p;
            _previewCard = card;
            p.Play(Math.Min(0.4, Math.Max(0, card.Clip.DurationSeconds * 0.1)));
            _previewTimer.Start();
            card.Invalidate();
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
        if (card != null && !card.IsDisposed)
        {
            card.Previewing = false;
            card.Surface.Visible = false;
            card.Surface.Player = null;
            card.Invalidate();
        }
    }

    private void TogglePreviewSound()
    {
        _host.Settings.PreviewSoundEnabled = !_host.Settings.PreviewSoundEnabled;
        _host.MarkSettingsDirty();
        bool on = _host.Settings.PreviewSoundEnabled;
        foreach (Control c in _grid.Controls) if (c is ClipCard card) card.SetPreviewSoundState(on);
        UpdateSoundButton();
        _host.SetToast(on ? "Preview sound ON – hover previews now play audio." : "Preview sound OFF – hover previews are muted.", on ? ToastKind.Info : ToastKind.Warning, 3);
        if (_previewCard != null && _previewPlayer != null)
        {
            var card = _previewCard;
            StopPreview();
            StartPreview(card);
        }
    }

    // ------------------------------------------------------------------ Aktionen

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

    private async Task PinClipAsync(LibraryClip clip)
    {
        StopPreview();
        if (clip.IsCloudOnly)
        {
            await _host.DownloadCloudClipAsync(clip);
            ReloadFromLibrary();
            return;
        }
        await _host.TogglePinAsync(clip);
        ReloadFromLibrary();
    }

    private async Task RenameClipAsync(LibraryClip clip)
    {
        StopPreview();
        using var dlg = new RenameDialog(ClipTitles.IsUntitled(clip) ? string.Empty : clip.Title);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string newTitle = dlg.NewTitle;
        if (string.IsNullOrWhiteSpace(newTitle)) return;
        bool cloudOnly = clip.IsCloudOnly;
        _host.SetToast(cloudOnly ? "Renaming clip in the cloud …" : "Updating title (MKV tag + file name) …", ToastKind.Info, 4);
        try
        {
            var updated = await _host.RenameClipAsync(clip, newTitle.Trim());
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

    // ------------------------------------------------------------------ Layout / Zeichnung

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_searchBox is null || _refreshButton is null || _rebuildButton is null || _soundButton is null || _countLabel is null || _grid is null || _emptyLabel is null ||
            _sourceBox is null || _titleBox is null || _monitorBox is null || _presenceBox is null || _deviceBox is null || _sortBox is null) return;
        int pad = Theme.S(this, 16);
        int top = Theme.S(this, 8);
        int h = Theme.S(this, 28);
        int searchW = Math.Min(Theme.S(this, 230), Math.Max(Theme.S(this, 150), Width / 4));
        _searchBox.Bounds = new Rectangle(pad, top + 1, searchW, h);
        int soundW = Theme.S(this, 172);
        _soundButton.Bounds = new Rectangle(pad + searchW + Theme.S(this, 8), top, soundW, h);
        int countX = _soundButton.Right + Theme.S(this, 10);
        int rx = Width - pad;
        _rebuildButton.Bounds = new Rectangle(rx - Theme.S(this, 196), top, Theme.S(this, 196), h); rx -= Theme.S(this, 202);
        _refreshButton.Bounds = new Rectangle(rx - Theme.S(this, 108), top, Theme.S(this, 108), h); rx -= Theme.S(this, 114);
        _countLabel.Bounds = new Rectangle(countX, top, Math.Max(Theme.S(this, 40), rx - countX), h);

        int fy = top + h + Theme.S(this, 8);
        int labelH = Theme.S(this, 14);
        int fh = Theme.S(this, 27);
        int gap = Theme.S(this, 8);
        int avail = Width - pad * 2;
        int colW = Math.Max(Theme.S(this, 90), (avail - gap * 5) / 6);
        var filters = new (DropdownBox Box, string Label)[]
        {
            (_sourceBox, "Source"), (_titleBox, "Titles"), (_monitorBox, "Monitor"),
            (_presenceBox, "Presence"), (_deviceBox, "Device"), (_sortBox, "Sort")
        };
        _filterLabels.Clear();
        int x = pad;
        foreach (var (box, label) in filters)
        {
            box.Bounds = new Rectangle(x, fy + labelH + Theme.S(this, 2), colW, fh);
            _filterLabels.Add((label, x, colW));
            x += colW + gap;
        }

        int gridTop = fy + labelH + Theme.S(this, 2) + fh + Theme.S(this, 8);
        _grid.Bounds = new Rectangle(pad, gridTop, Width - pad * 2, Math.Max(Theme.S(this, 120), Height - gridTop - Theme.S(this, 8)));
        _emptyLabel.Bounds = _grid.Bounds;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_sourceBox is null || _filterLabels.Count == 0) return;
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
            _tips.Dispose();
            foreach (var bmp in _thumbCache.Values) { try { bmp.Dispose(); } catch { /* ignore */ } }
            _thumbCache.Clear();
            foreach (var bmp in _retiredThumbs) { try { bmp.Dispose(); } catch { /* ignore */ } }
            _retiredThumbs.Clear();
        }
        base.Dispose(disposing);
    }
}
