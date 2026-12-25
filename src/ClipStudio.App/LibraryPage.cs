using System.Diagnostics;
using System.Drawing.Drawing2D;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Bibliothek: Liste der Master-MKVs (aus library.db / MKV-Tags), Suche, Export, Umbenennen.</summary>
internal sealed class LibraryPage : Panel
{
    private const int MaxRows = 150;

    private sealed class LibraryRow : RoundedPanel
    {
        private readonly FlatButton _exportButton;
        private readonly FlatButton _renameButton;
        private readonly FlatButton _folderButton;
        public LibraryClip Clip { get; }
        public event EventHandler? ExportRequested, RenameRequested, OpenFolderRequested;

        public LibraryRow(LibraryClip clip)
        {
            Clip = clip;
            FillColor = Theme.Card;
            BorderColor = Theme.BorderSoft;
            Radius = 13;
            Height = Theme.S(this, 62);
            Margin = new Padding(0, 0, 0, Theme.S(this, 6));
            BackColor = Theme.Bg;

            _exportButton = new FlatButton { Style = ButtonStyle.Dark, Icon = AppIcon.Save, IconSize = 12, Text = "Exportieren", Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
            _exportButton.Click += (_, _) => ExportRequested?.Invoke(this, EventArgs.Empty);
            _renameButton = new FlatButton { Style = ButtonStyle.Dark, Icon = AppIcon.Note, IconSize = 12, Text = "Umbenennen", Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
            _renameButton.Click += (_, _) => RenameRequested?.Invoke(this, EventArgs.Empty);
            _folderButton = new FlatButton { Style = ButtonStyle.Ghost, Icon = AppIcon.Folder, IconSize = 15, Radius = 9, BackColor = Theme.Card };
            _folderButton.Click += (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty);
            Controls.AddRange([_exportButton, _renameButton, _folderButton]);

            var tips = new ToolTip { AutoPopDelay = 10000, InitialDelay = 350, ShowAlways = true };
            string tip = $"{clip.Title}\n{UiFormat.ClipMeta(clip)}\n{clip.FilePath}";
            if (!string.IsNullOrWhiteSpace(clip.OriginalFileName)) tip += $"\nMedal-Original: {clip.OriginalFileName}";
            tips.SetToolTip(this, tip);
            tips.SetToolTip(_exportButton, "Spuren mischen und als MP4/MKV exportieren");
            tips.SetToolTip(_renameButton, "Titel ändern (MKV-Tag aktualisieren + Datei umbenennen)");
            tips.SetToolTip(_folderButton, "Clip im Explorer anzeigen");
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (_exportButton is null) return;
            int pad = Theme.S(this, 12), h = Theme.S(this, 28), y = (Height - h) / 2;
            int x = Width - pad;
            _folderButton.Bounds = new Rectangle(x - Theme.S(this, 30), y, Theme.S(this, 30), h); x -= Theme.S(this, 36);
            _renameButton.Bounds = new Rectangle(x - Theme.S(this, 112), y, Theme.S(this, 112), h); x -= Theme.S(this, 118);
            _exportButton.Bounds = new Rectangle(x - Theme.S(this, 110), y, Theme.S(this, 110), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = Theme.S(this, 12);
            Color accent = Clip.Source == "medal" ? Theme.Purple : Theme.Accent;
            var badge = new RectangleF(pad, (Height - Theme.S(this, 30)) / 2f, Theme.S(this, 30), Theme.S(this, 30));
            Theme.FillRound(g, Theme.Alpha(accent, 28), badge, Theme.S(this, 9));
            Theme.DrawRound(g, Theme.Alpha(accent, 64), 1f, badge, Theme.S(this, 9));
            Theme.DrawIcon(g, Clip.VideoTracks > 0 ? AppIcon.Waveform : AppIcon.Note, new RectangleF(badge.X + Theme.S(this, 8), badge.Y + Theme.S(this, 8), Theme.S(this, 14), Theme.S(this, 14)), accent);

            int left = Theme.S(this, 52);
            int right = _exportButton.Left - Theme.S(this, 10);
            int w = Math.Max(20, right - left);
            TextRenderer.DrawText(g, Clip.Title, Theme.FontButton, new Rectangle(left, Theme.S(this, 7), w, Theme.S(this, 20)), Theme.Text, Theme.LeftCenter);
            TextRenderer.DrawText(g, UiFormat.ClipTitle(Clip.RecordedAtLocal) + "  ·  " + UiFormat.ClipMeta(Clip), Theme.FontTiny, new Rectangle(left, Theme.S(this, 27), w, Theme.S(this, 20)), Theme.TextMuted, Theme.LeftCenter);
        }
    }

    private readonly MainForm _host;
    private readonly TextBox _searchBox;
    private readonly FlatButton _refreshButton;
    private readonly FlatButton _rebuildButton;
    private readonly FlowLayoutPanel _flow;
    private readonly Label _emptyLabel;
    private readonly Label _countLabel;
    private List<LibraryClip> _allClips = [];
    private bool _syncing;
    private bool _busy;

    public LibraryPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _searchBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.FontBase, PlaceholderText = "Suchen: Titel, Monitor, Quelle, Datum …"
        };
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        Controls.Add(_searchBox);

        _refreshButton = new FlatButton { Text = "Aktualisieren", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _refreshButton.Click += async (_, _) => await SyncAsync(true);
        Controls.Add(_refreshButton);

        _rebuildButton = new FlatButton { Text = "Index aus MKVs neu aufbauen", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _rebuildButton.Click += async (_, _) => await RebuildIndexAsync();
        Controls.Add(_rebuildButton);

        _countLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, Text = "" };
        Controls.Add(_countLabel);

        _flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            BackColor = Theme.Bg, Padding = new Padding(0, 0, Theme.S(this, 2), 0), TabStop = false
        };
        _flow.Resize += (_, _) => AdjustRowWidths();
        Controls.Add(_flow);

        _emptyLabel = new Label
        {
            BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontTitle, TextAlign = ContentAlignment.MiddleCenter,
            Text = "Noch keine Clips.\n\nStarte den Clip-Puffer und drücke F9 oder importiere Medal-Clips.\nDie Bibliothek wird ausschließlich aus den MKV-Dateien im Ordner „clips“ aufgebaut."
        };
        Controls.Add(_emptyLabel);

        _ = SyncAsync(false);
    }

    public void OnActivated()
    {
        ReloadFromLibrary();
        _ = SyncAsync(false);
    }

    private async Task SyncAsync(bool manual)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            if (string.IsNullOrWhiteSpace(_host.FfprobePath) || !File.Exists(_host.FfprobePath))
            {
                _countLabel.Text = "ffprobe nicht gefunden – Bibliothek kann nicht synchronisiert werden.";
                ReloadFromLibrary();
                return;
            }
            _countLabel.Text = "Synchronisiere Bibliothek mit den MKV-Dateien …";
            var res = await Task.Run(() => _host.Library.SyncAsync());
            _syncing = false;
            ReloadFromLibrary();
            if (manual) _host.SetToast(res.Probed > 0 || res.Removed > 0 ? $"Bibliothek synchronisiert: {res.Probed} neu/geändert, {res.Removed} entfernt." : "Bibliothek ist aktuell.", ToastKind.Info, 3.5);
        }
        catch (Exception ex)
        {
            Log.Error("Bibliotheks-Sync fehlgeschlagen", ex);
            _syncing = false;
            _countLabel.Text = "Sync-Fehler: " + ex.Message;
        }
    }

    private async Task RebuildIndexAsync()
    {
        if (_busy || _syncing) return;
        var r = MessageBox.Show(this, "Bibliotheks-Index vollständig aus den MKV-Dateien neu aufbauen?\nDie MKVs selbst bleiben unverändert.", "Index neu aufbauen", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        _busy = true;
        _rebuildButton.Enabled = false;
        _refreshButton.Enabled = false;
        try
        {
            var progress = new Progress<SyncProgress>(p => _countLabel.Text = $"Baue Index neu auf: {p.Done}/{p.Total} – {p.Current}");
            var res = await Task.Run(() => _host.Library.RebuildAsync(progress));
            _host.SetToast($"Index neu aufgebaut: {res.TotalFiles} MKVs, {res.Errors} Fehler.", res.Errors > 0 ? ToastKind.Warning : ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Error("Index-Neuaufbau fehlgeschlagen", ex);
            _host.SetToast("Index-Neuaufbau fehlgeschlagen: " + ex.Message, ToastKind.Error, 6);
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
        try { _allClips = _host.Library.GetAll(); }
        catch (Exception ex) { Log.Warn("Bibliothek konnte nicht gelesen werden", ex); _allClips = []; }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (IsDisposed) return;
        string q = _searchBox.Text.Trim();
        IEnumerable<LibraryClip> items = _allClips;
        if (q.Length > 0)
        {
            string[] terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            items = items.Where(c =>
            {
                string hay = $"{c.Title} {c.Monitors} {c.SourceLabel} {c.ModeLabel} {c.OriginalFileName} {c.RecordedAtLocal:yyyy-MM-dd HH:mm} {UiFormat.ClipTitle(c.RecordedAtLocal)} {c.FileName} {c.ResolutionLabel}".ToLowerInvariant();
                return terms.All(t => hay.Contains(t.ToLowerInvariant()));
            });
        }
        var list = items.Take(MaxRows).ToList();
        int total = _allClips.Count;
        int filtered = q.Length > 0 ? items.Count() : total;
        _countLabel.Text = total == 0
            ? "Keine Clips in der Bibliothek."
            : (q.Length > 0 ? $"{filtered} Treffer (von {total})" : $"{total} Clip(s)") + (filtered > MaxRows ? $" – zeige die neuesten {MaxRows}, Suche zum Eingrenzen" : $" · Ordner: {_host.Library.ClipsDir}");

        _flow.SuspendLayout();
        foreach (Control c in _flow.Controls.Cast<Control>().ToList()) c.Dispose();
        _flow.Controls.Clear();
        foreach (var clip in list)
        {
            var row = new LibraryRow(clip);
            var captured = clip;
            row.ExportRequested += (_, _) => ExportClip(captured);
            row.RenameRequested += (_, _) => _ = RenameClipAsync(captured);
            row.OpenFolderRequested += (_, _) => OpenClipInExplorer(captured);
            _flow.Controls.Add(row);
        }
        _flow.Visible = list.Count > 0;
        _emptyLabel.Visible = list.Count == 0;
        _flow.ResumeLayout(true);
        AdjustRowWidths();
        _flow.AutoScrollPosition = Point.Empty;
    }

    private void AdjustRowWidths()
    {
        int width = _flow.ClientSize.Width - Theme.S(this, 8);
        if (width < Theme.S(this, 200)) return;
        foreach (Control c in _flow.Controls) if (c.Width != width) c.Width = width;
    }

    private void ExportClip(LibraryClip clip)
    {
        if (!File.Exists(clip.FilePath))
        {
            _host.SetToast("Clip-Datei nicht gefunden – bitte Bibliothek aktualisieren.", ToastKind.Warning, 4);
            return;
        }
        using var dlg = new ExportDialog(_host, clip);
        dlg.ShowDialog(this);
    }

    private async Task RenameClipAsync(LibraryClip clip)
    {
        using var dlg = new RenameDialog(clip.Title);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string newTitle = dlg.NewTitle;
        if (string.IsNullOrWhiteSpace(newTitle) || newTitle.Trim() == clip.Title) return;
        _host.SetToast("Titel wird aktualisiert (MKV-Tag + Dateiname) …", ToastKind.Info, 4);
        try
        {
            var updated = await Task.Run(() => _host.Library.RetagAndRenameAsync(clip, newTitle.Trim()));
            ReloadFromLibrary();
            _host.SetToast($"Titel geändert: {updated.Title}", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Error("Umbenennen fehlgeschlagen", ex);
            _host.SetToast("Umbenennen fehlgeschlagen: " + ex.Message, ToastKind.Error, 7);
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
            Log.Warn("Explorer konnte nicht geöffnet werden", ex);
            _host.SetToast("Ordner konnte nicht geöffnet werden: " + ex.Message, ToastKind.Warning, 4);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_searchBox is null) return;
        int pad = Theme.S(this, 16);
        int top = Theme.S(this, 8);
        int h = Theme.S(this, 28);
        _searchBox.Bounds = new Rectangle(pad, top + 1, Theme.S(this, 310), h);
        int rx = Width - pad;
        _rebuildButton.Bounds = new Rectangle(rx - Theme.S(this, 208), top, Theme.S(this, 208), h); rx -= Theme.S(this, 214);
        _refreshButton.Bounds = new Rectangle(rx - Theme.S(this, 122), top, Theme.S(this, 122), h);
        _countLabel.Bounds = new Rectangle(pad, top + Theme.S(this, 34), Width - pad * 2, Theme.S(this, 18));
        int listTop = top + Theme.S(this, 58);
        _flow.Bounds = new Rectangle(pad, listTop, Width - pad * 2, Math.Max(Theme.S(this, 120), Height - listTop - Theme.S(this, 10)));
        _emptyLabel.Bounds = _flow.Bounds;
    }
}
