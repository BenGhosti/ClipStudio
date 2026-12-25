using System.Diagnostics;
using System.Drawing.Drawing2D;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// Bibliothek als Karten-Raster (wie Medal): Vorschaubilder, Hover-Vorschau (stumm, per Musiknote umschaltbar),
/// Klick öffnet den In-App-Viewer. Stift-Icon = direkt umbenennen. Suche + Filter + Sortierung.
/// </summary>
internal sealed class LibraryPage : Panel
{
    private const int MaxCards = 240;

    private sealed class ClipCard : Control
    {
        private readonly FlatButton _noteButton;
        private readonly FlatButton _renameButton;
        private readonly FlatButton _folderButton;
        private Image? _thumb;
        private bool _hoverCard;
        private bool _opening;

        public LibraryClip Clip { get; }
        public VideoSurface Surface { get; }
        public bool HasThumbRequest { get; set; }
        public bool IsHovered => _hoverCard || ClientRectangle.Contains(PointToClient(Cursor.Position));
        public bool Previewing { get; set; }

        public event EventHandler? OpenRequested, RenameRequested, FolderRequested, HoverStart, HoverEnd, PreviewSoundToggleRequested;

        public ClipCard(LibraryClip clip, ToolTip? tips)
        {
            Clip = clip;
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
            Controls.Add(_noteButton);
            Controls.Add(_renameButton);
            Controls.Add(_folderButton);

            if (tips != null)
            {
                string tip = $"{ClipTitles.DisplayTitle(clip)}\n{UiFormat.ClipMeta(clip)}\n{clip.FilePath}\nClick to open the viewer";
                if (!string.IsNullOrWhiteSpace(clip.OriginalFileName)) tip += $"\nMedal original: {clip.OriginalFileName}";
                tips.SetToolTip(this, tip);
                tips.SetToolTip(_noteButton, "Preview sound on/off (hover previews play audio when on)");
                tips.SetToolTip(_renameButton, "Rename clip (MKV tag + file name)");
                tips.SetToolTip(_folderButton, "Show clip in Explorer");
            }
        }

        private static FlatButton MakeIconButton(AppIcon icon) => new()
        {
            Style = ButtonStyle.Ghost, Icon = icon, IconSize = 14, Radius = 8, BackColor = Theme.Card, TabStop = false
        };

        public void SetPreviewSoundState(bool on)
        {
            if (_noteButton.IsDisposed) return;
            _noteButton.ForegroundOverride = on ? Theme.Accent : Theme.TextDim;
            _noteButton.Invalidate();
        }

        public void SetThumbnail(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Invalidate(); return; }
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var img = Image.FromStream(fs);
                _thumb = new Bitmap(img);
                Invalidate();
            }
            catch (Exception ex) { Log.Warn("Thumbnail could not be loaded: " + path, ex); }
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
            if (Surface is null || _renameButton is null || _folderButton is null || _noteButton is null) return;
            Surface.Bounds = ImageRect;
            int b = Theme.S(this, 28), gap = Theme.S(this, 2);
            int y = Height - Theme.S(this, 8) - b - Theme.S(this, 5);
            int x = Width - Pad - b;
            _folderButton.Bounds = new Rectangle(x, y, b, b); x -= b + gap;
            _renameButton.Bounds = new Rectangle(x, y, b, b); x -= b + gap;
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

            // Fußzeile
            int fy = Height - Theme.S(this, 8) - Theme.S(this, 28);
            TextRenderer.DrawText(g, hot ? "Click to open" : "", Theme.FontTiny, new Rectangle(tx, fy, _noteButton.Left - tx - Theme.S(this, 6), Theme.S(this, 28)), Theme.Accent, Theme.LeftCenter);
        }

        private static string CompactDuration(double seconds)
        {
            long t = Math.Max(0, (long)Math.Round(seconds));
            return t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60}:{t % 60:00}";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _thumb?.Dispose(); _thumb = null; }
            base.Dispose(disposing);
        }
    }

    private readonly MainForm _host;
    private readonly TextBox _searchBox;
    private readonly DropdownBox _sourceBox, _titleBox, _monitorBox, _sortBox;
    private readonly FlatButton _refreshButton;
    private readonly FlatButton _rebuildButton;
    private readonly Label _countLabel;
    private readonly FlowLayoutPanel _grid;
    private readonly Label _emptyLabel;
    private readonly ToolTip _tips;

    private List<LibraryClip> _allClips = [];
    private readonly List<string> _monitorValues = ["all"];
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
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        Controls.Add(_searchBox);

        _sourceBox = MakeFilterBox(["All sources", "ClipStudio", "Medal Import", "External"]);
        _sourceBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        _titleBox = MakeFilterBox(["All titles", "Untitled only", "Named only"]);
        _titleBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        _monitorBox = MakeFilterBox(["All monitors", "Audio only"]);
        _monitorBox.SelectedIndexChanged += (_, _) => { if (!_loadingMonitorOptions) ApplyFilter(); };
        _sortBox = MakeFilterBox(["Newest first", "Oldest first", "Title A–Z", "Largest first", "Longest first"]);
        _sortBox.SelectedIndexChanged += (_, _) => ApplyFilter();
        Controls.AddRange([_sourceBox, _titleBox, _monitorBox, _sortBox]);

        _refreshButton = new FlatButton { Text = "Refresh", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _refreshButton.Click += async (_, _) => await SyncAsync(true);
        Controls.Add(_refreshButton);

        _rebuildButton = new FlatButton { Text = "Rebuild index from MKVs", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _rebuildButton.Click += async (_, _) => await RebuildIndexAsync();
        Controls.Add(_rebuildButton);

        _countLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, Text = "", TextAlign = ContentAlignment.MiddleRight };
        Controls.Add(_countLabel);

        _grid = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoScroll = true,
            BackColor = Theme.Bg, Padding = new Padding(0), TabStop = false
        };
        _grid.Resize += (_, _) => { LayoutCards(); LoadVisibleThumbs(); };
        _grid.Scroll += (_, _) => { StopPreview(); LoadVisibleThumbs(); };
        _grid.MouseWheel += (_, _) =>
        {
            StopPreview();
            try { BeginInvoke(new Action(LoadVisibleThumbs)); } catch { /* ignore */ }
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
        ReloadFromLibrary();
        _ = SyncAsync(false);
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
                ReloadFromLibrary();
                return;
            }
            _countLabel.Text = "Synchronizing library with the MKV files …";
            var res = await Task.Run(() => _host.Library.SyncAsync());
            _syncing = false;
            ReloadFromLibrary();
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

    public void ReloadFromLibrary()
    {
        if (IsDisposed) return;
        StopPreview();
        try { _allClips = _host.Library.GetAll(); }
        catch (Exception ex) { Log.Warn("Library could not be read", ex); _allClips = []; }
        UpdateMonitorOptions();
        ApplyFilter();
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
        Sort = _sortBox.SelectedIndex switch { 1 => "oldest", 2 => "title", 3 => "largest", 4 => "longest", _ => "newest" }
    };

    private void ApplyFilter()
    {
        if (IsDisposed || _grid is null) return;
        StopPreview();
        var query = BuildQuery();
        var filtered = query.Apply(_allClips);
        var list = filtered.Take(MaxCards).ToList();
        int total = _allClips.Count;
        int untitledCount = _allClips.Count(c => ClipTitles.IsUntitled(c));
        bool filteredActive = query.Text.Trim().Length > 0 || query.Source != "all" || query.TitleKind != "all" || query.Monitor != "all";
        if (total == 0) _countLabel.Text = "No clips in the library.";
        else
        {
            string left = filteredActive ? $"{filtered.Count} of {total} clips ({untitledCount} untitled)" : $"{total} clips · {untitledCount} untitled";
            if (filtered.Count > MaxCards) left += $" · showing the first {MaxCards} – use search/filters to narrow down";
            _countLabel.Text = left;
        }

        bool soundOn = _host.Settings.PreviewSoundEnabled;
        _grid.SuspendLayout();
        foreach (Control c in _grid.Controls.Cast<Control>().ToList()) c.Dispose();
        _grid.Controls.Clear();
        foreach (var clip in list)
        {
            var card = new ClipCard(clip, _tips);
            card.SetPreviewSoundState(soundOn);
            var captured = clip;
            card.OpenRequested += (_, _) => OpenViewer(captured);
            card.RenameRequested += (_, _) => _ = RenameClipAsync(captured);
            card.FolderRequested += (_, _) => OpenClipInExplorer(captured);
            card.PreviewSoundToggleRequested += (_, _) => TogglePreviewSound();
            card.HoverStart += (_, _) => OnCardHoverStart(card);
            card.HoverEnd += (_, _) => OnCardHoverEnd(card);
            _grid.Controls.Add(card);
        }
        _grid.Visible = list.Count > 0;
        _emptyLabel.Visible = list.Count == 0;
        if (list.Count == 0)
            _emptyLabel.Text = total == 0 && !filteredActive
                ? "No clips yet.\n\nStart the Clip Buffer and press F9, or import Medal clips.\nThe library is built exclusively from the MKV files in the “clips” folder."
                : "No clips match the current search or filters.\n\nTry clearing the search box or choosing “All …” in the filters.";
        LayoutCards();
        _grid.ResumeLayout(true);
        _grid.AutoScrollPosition = Point.Empty;
        LoadVisibleThumbs();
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
            if (!card.Bounds.IntersectsWith(view)) continue;
            card.HasThumbRequest = true;
            _ = LoadThumbAsync(card);
        }
    }

    private async Task LoadThumbAsync(ClipCard card)
    {
        string? path = ThumbnailService.PathFor(AppPaths.DataDir, card.Clip);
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
        if (path == null) return;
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
        card.SetThumbnail(path);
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
        if (string.IsNullOrWhiteSpace(ff) || !File.Exists(ff) || !File.Exists(card.Clip.FilePath)) return;
        StopPreview();
        try
        {
            bool sound = _host.Settings.PreviewSoundEnabled;
            // Mit Ton: ClipStudio-Master spielen ihren Mix (Spur 0), Medal-Multi-Track-Clips werden komplett gemischt.
            List<AudioMixStem>? stems = sound ? MediaCommands.BuildPreviewStems(card.Clip, 0.8) : null;
            var p = new FfmpegMediaPlayer(ff, card.Clip.FilePath, 0, 384, 216, 24, loop: true, audioEnabled: sound && stems is { Count: > 0 }, card.Clip.DurationSeconds, stems);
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
        _host.SetToast(on ? "Preview sound on – hover previews play audio." : "Preview sound off – hover previews are muted.", ToastKind.Info, 2.5);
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
        if (!File.Exists(clip.FilePath))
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
    }

    private async Task RenameClipAsync(LibraryClip clip)
    {
        StopPreview();
        using var dlg = new RenameDialog(ClipTitles.IsUntitled(clip) ? string.Empty : clip.Title);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string newTitle = dlg.NewTitle;
        if (string.IsNullOrWhiteSpace(newTitle)) return;
        _host.SetToast("Updating title (MKV tag + file name) …", ToastKind.Info, 4);
        try
        {
            var updated = await Task.Run(() => _host.Library.RetagAndRenameAsync(clip, newTitle.Trim()));
            ReloadFromLibrary();
            _host.SetToast($"Title changed: {ClipTitles.DisplayTitle(updated)}", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Error("Renaming failed", ex);
            _host.SetToast("Renaming failed: " + ex.Message, ToastKind.Error, 7);
        }
    }

    private void OpenClipInExplorer(LibraryClip clip)
    {
        try
        {
            if (File.Exists(clip.FilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{clip.FilePath}\"") { UseShellExecute = true });
            else if (Directory.Exists(_host.Library.ClipsDir))
                Process.Start(new ProcessStartInfo { FileName = _host.Library.ClipsDir, UseShellExecute = true });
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
        if (_searchBox is null || _refreshButton is null || _rebuildButton is null || _countLabel is null || _grid is null || _emptyLabel is null ||
            _sourceBox is null || _titleBox is null || _monitorBox is null || _sortBox is null) return;
        int pad = Theme.S(this, 16);
        int top = Theme.S(this, 8);
        int h = Theme.S(this, 28);
        _searchBox.Bounds = new Rectangle(pad, top + 1, Theme.S(this, 320), h);
        int rx = Width - pad;
        _rebuildButton.Bounds = new Rectangle(rx - Theme.S(this, 196), top, Theme.S(this, 196), h); rx -= Theme.S(this, 202);
        _refreshButton.Bounds = new Rectangle(rx - Theme.S(this, 108), top, Theme.S(this, 108), h);

        int fy = top + h + Theme.S(this, 6);
        int fh = Theme.S(this, 27);
        _sourceBox.Bounds = new Rectangle(pad + Theme.S(this, 48), fy, Theme.S(this, 142), fh);
        _titleBox.Bounds = new Rectangle(pad + Theme.S(this, 246), fy, Theme.S(this, 128), fh);
        _monitorBox.Bounds = new Rectangle(pad + Theme.S(this, 432), fy, Theme.S(this, 186), fh);
        _sortBox.Bounds = new Rectangle(pad + Theme.S(this, 668), fy, Theme.S(this, 150), fh);
        _countLabel.Bounds = new Rectangle(pad + Theme.S(this, 828), fy, Math.Max(Theme.S(this, 60), Width - pad - (pad + Theme.S(this, 828))), fh);

        int gridTop = fy + fh + Theme.S(this, 8);
        _grid.Bounds = new Rectangle(pad, gridTop, Width - pad * 2, Math.Max(Theme.S(this, 120), Height - gridTop - Theme.S(this, 8)));
        _emptyLabel.Bounds = _grid.Bounds;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_sourceBox is null) return;
        void L(string t, int x) => TextRenderer.DrawText(e.Graphics, t, Theme.FontSmall, new Rectangle(x, _sourceBox.Top, Theme.S(this, 46), _sourceBox.Height), Theme.TextMuted, Theme.LeftCenter);
        L("Source", _sourceBox.Left - Theme.S(this, 46));
        L("Titles", _titleBox.Left - Theme.S(this, 44));
        L("Monitor", _monitorBox.Left - Theme.S(this, 52));
        L("Sort", _sortBox.Left - Theme.S(this, 32));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopPreview();
            _previewCue.Dispose();
            _previewTimer.Dispose();
            _thumbGate.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
