using System.Drawing.Drawing2D;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>
/// Speicherverwaltung: Belegung anzeigen, Datenordner wechseln/verschieben und den Index aus den MKVs
/// neu aufbauen (Pfad ist mit dem aktuellen Datenordner vorbelegt), Cache leeren.
/// </summary>
internal sealed class StorageManagerDialog : Form
{
    private sealed class DrawCard : RoundedPanel
    {
        public Action<Graphics, DrawCard>? Painter;
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Painter?.Invoke(e.Graphics, this); }
    }

    private readonly MainForm _host;
    private readonly string _currentDir;
    private readonly DrawCard _storageCard, _changeCard, _cacheCard;
    private readonly TextBox _pathBox;
    private readonly FlatButton _browseButton, _useButton, _moveButton, _rebuildButton, _clearCacheButton, _closeButton;
    private readonly Label _statusLabel;
    private StorageStats _stats;
    private bool _busy, _built;

    /// <summary>Neuer/zu verwendender Datenordner (null = unverändert).</summary>
    public string? ResultDataDir { get; private set; }

    public StorageManagerDialog(MainForm host)
    {
        _host = host;
        _currentDir = AppPaths.DataDir;
        _stats = StorageService.GetStats(_currentDir);

        AutoScaleMode = AutoScaleMode.None;
        Text = "ClipStudio – Storage manager";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(Theme.S(this, 760), Theme.S(this, 606));
        try { Icon = host.Icon; } catch { /* ignore */ }

        var title = new Label { Text = "Storage manager", BackColor = Theme.Bg, ForeColor = Theme.Text, Font = new Font(Theme.FontFamilySemibold, 14f, FontStyle.Regular, GraphicsUnit.Point), Bounds = new Rectangle(Theme.S(this, 20), Theme.S(this, 12), Theme.S(this, 700), Theme.S(this, 30)) };
        var sub = new Label { Text = "Disk usage, data folder (change / move) and rebuilding the library index from the MKV files.", BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, Bounds = new Rectangle(Theme.S(this, 20), Theme.S(this, 42), Theme.S(this, 720), Theme.S(this, 18)) };
        Controls.AddRange([title, sub]);

        _storageCard = MakeCard();
        _changeCard = MakeCard();
        _cacheCard = MakeCard();
        Controls.AddRange([_storageCard, _changeCard, _cacheCard]);
        _storageCard.Painter = PaintStorageCard;
        _changeCard.Painter = PaintChangeCard;
        _cacheCard.Painter = PaintCacheCard;

        _pathBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall,
            Text = _currentDir
        };
        _pathBox.TextChanged += (_, _) => UpdateButtonStates();
        _changeCard.Controls.Add(_pathBox);
        _browseButton = new FlatButton { Text = "Browse…", Style = ButtonStyle.Dark, Radius = 8, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _browseButton.Click += (_, _) => Browse();
        _changeCard.Controls.Add(_browseButton);
        _useButton = new FlatButton { Text = "Use folder & rebuild index", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _useButton.Click += async (_, _) => await UseFolderAsync();
        _changeCard.Controls.Add(_useButton);
        _moveButton = new FlatButton { Text = "Move all data here", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _moveButton.Click += async (_, _) => await MoveAllAsync();
        _changeCard.Controls.Add(_moveButton);
        _rebuildButton = new FlatButton { Text = "Rebuild index now", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _rebuildButton.Click += async (_, _) => await RebuildCurrentAsync();
        _changeCard.Controls.Add(_rebuildButton);

        _clearCacheButton = new FlatButton { Text = "Clear cache", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _clearCacheButton.Click += (_, _) => ClearCache();
        _cacheCard.Controls.Add(_clearCacheButton);

        _statusLabel = new Label { BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall, AutoEllipsis = true, UseMnemonic = false, Text = "Ready." };
        _closeButton = new FlatButton { Text = "Close", Style = ButtonStyle.Ghost, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButton };
        _closeButton.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.AddRange([_statusLabel, _closeButton]);
    }

    private static DrawCard MakeCard() => new() { FillColor = Theme.Card, BorderColor = Theme.Border, Radius = 16, BackColor = Theme.Bg };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_built) return;
        _built = true;
        try { int dark = 1; _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { /* ignore */ }
        LayoutChildren();
        UpdateButtonStates();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutChildren(); }

    private void LayoutChildren()
    {
        if (!_built) return;
        int pad = Theme.S(this, 20), w = ClientSize.Width - pad * 2;
        int y = Theme.S(this, 68);
        _storageCard.Bounds = new Rectangle(pad, y, w, Theme.S(this, 146)); y += _storageCard.Height + Theme.S(this, 10);
        _changeCard.Bounds = new Rectangle(pad, y, w, Theme.S(this, 186)); y += _changeCard.Height + Theme.S(this, 10);
        _cacheCard.Bounds = new Rectangle(pad, y, w, Theme.S(this, 104));

        int cw = _changeCard.Width;
        int fh = Theme.S(this, 27);
        int browseW = Theme.S(this, 92);
        _pathBox.Bounds = new Rectangle(Theme.S(this, 92), Theme.S(this, 36), cw - Theme.S(this, 92) - Theme.S(this, 14) - browseW - Theme.S(this, 8), fh);
        _browseButton.Bounds = new Rectangle(cw - Theme.S(this, 14) - browseW, Theme.S(this, 36), browseW, fh);
        int by = Theme.S(this, 136), bh = Theme.S(this, 34);
        _useButton.Bounds = new Rectangle(Theme.S(this, 14), by, Theme.S(this, 196), bh);
        _moveButton.Bounds = new Rectangle(Theme.S(this, 218), by, Theme.S(this, 166), bh);
        _rebuildButton.Bounds = new Rectangle(Theme.S(this, 392), by, Theme.S(this, 154), bh);

        _clearCacheButton.Bounds = new Rectangle(Theme.S(this, 14), Theme.S(this, 62), Theme.S(this, 132), Theme.S(this, 32)); // relativ zur Karte!

        int bottomY = ClientSize.Height - Theme.S(this, 50);
        _closeButton.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 110), bottomY, Theme.S(this, 110), Theme.S(this, 36));
        _statusLabel.Bounds = new Rectangle(pad, bottomY - Theme.S(this, 2), ClientSize.Width - pad * 2 - Theme.S(this, 122), Theme.S(this, 40));
    }

    private void UpdateButtonStates()
    {
        string target = _pathBox.Text.Trim();
        bool same = string.Equals(SafeFullPath(target), Path.TrimEndingDirectorySeparator(Path.GetFullPath(_currentDir)), StringComparison.OrdinalIgnoreCase);
        _useButton.Enabled = !_busy && target.Length > 0;
        _moveButton.Enabled = !_busy && target.Length > 0 && !same;
        _rebuildButton.Enabled = !_busy;
        _clearCacheButton.Enabled = !_busy;
        _browseButton.Enabled = !_busy;
        _pathBox.Enabled = !_busy;
        _closeButton.Enabled = !_busy;
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); } catch { return path; }
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        if (!string.IsNullOrEmpty(status)) { _statusLabel.Text = status; _statusLabel.ForeColor = busy ? Theme.Amber : Theme.TextMuted; }
        UpdateButtonStates();
    }

    private void RefreshStats() { _stats = StorageService.GetStats(_currentDir); _storageCard.Invalidate(); _cacheCard.Invalidate(); }

    // ------------------------------------------------------------------ Zeichnung

    private void PaintStorageCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        TextRenderer.DrawText(g, "STORAGE", Theme.FontSection, new Rectangle(pad, Theme.S(c, 10), w, Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter);
        var s = _stats;
        TextRenderer.DrawText(g, "Data folder:  " + s.DataDir, Theme.FontSmall, new Rectangle(pad, Theme.S(c, 32), w, Theme.S(c, 18)), Theme.Text, Theme.LeftCenter);
        string line2 = $"Clips: {s.ClipCount} · {UiFormat.FileSize(s.ClipsBytes)}   ·   Cache: {UiFormat.FileSize(s.CacheBytes)} (thumbnails {s.ThumbsFiles} files, {UiFormat.FileSize(s.ThumbsBytes)})   ·   Logs: {UiFormat.FileSize(s.LogsBytes)}   ·   Index: {UiFormat.FileSize(s.DbBytes)}";
        TextRenderer.DrawText(g, line2, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 53), w, Theme.S(c, 17)), Theme.TextMuted, Theme.LeftCenter);
        string line3 = s.DriveReady
            ? $"Used by ClipStudio: {UiFormat.FileSize(s.TotalBytes)}   ·   Drive: {UiFormat.FileSize(s.FreeBytes)} free of {UiFormat.FileSize(s.DriveTotalBytes)}"
            : $"Used by ClipStudio: {UiFormat.FileSize(s.TotalBytes)}";
        TextRenderer.DrawText(g, line3, Theme.FontTiny, new Rectangle(pad, Theme.S(c, 72), w, Theme.S(c, 17)), Theme.TextMuted, Theme.LeftCenter);
        // Laufwerksbalken (belegt / frei)
        var bar = new RectangleF(pad, Theme.S(c, 102), w, Theme.S(c, 7));
        Theme.FillRound(g, Theme.Input, bar, bar.Height / 2f);
        if (s.DriveReady && s.DriveTotalBytes > 0)
        {
            double used = Math.Clamp((s.DriveTotalBytes - s.FreeBytes) / (double)s.DriveTotalBytes, 0.01, 1.0);
            var fill = new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, (float)(bar.Width * used)), bar.Height);
            using var br = new LinearGradientBrush(new RectangleF(bar.X, bar.Y, Math.Max(2, bar.Width), bar.Height), Theme.Accent, Theme.Amber, 0f);
            Theme.FillRound(g, Theme.Accent, new RectangleF(bar.X, bar.Y, 1, bar.Height), 0f);
            var state = g.Save();
            using (var clipPath = Theme.RoundRect(bar, bar.Height / 2f)) { g.SetClip(clipPath, CombineMode.Intersect); g.FillRectangle(br, fill); }
            g.Restore(state);
        }
        TextRenderer.DrawText(g, "Installation and data are separate; clips are plain MKV files – the index is only a cache rebuilt from their tags.", Theme.FontTiny, new Rectangle(pad, Theme.S(c, 118), w, Theme.S(c, 16)), Theme.TextDim, Theme.LeftCenter);
    }

    private void PaintChangeCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        TextRenderer.DrawText(g, "CHANGE / MOVE / REBUILD INDEX", Theme.FontSection, new Rectangle(pad, Theme.S(c, 10), w, Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Data folder", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 36), Theme.S(c, 72), Theme.S(c, 27)), Theme.TextMuted, Theme.LeftCenter);
        var hint = new Rectangle(pad, Theme.S(c, 68), w, Theme.S(c, 60));
        TextRenderer.DrawText(g,
            "The field is pre-filled with the current data folder. “Use folder” switches to this folder and rebuilds the index from the MKVs inside its clips\\ subfolder (e.g. after moving the folder manually). " +
            "“Move all data here” moves clips, library.db, settings, logs and cache to the new folder and rebuilds the index afterwards.",
            Theme.FontTiny, hint, Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    private void PaintCacheCard(Graphics g, DrawCard c)
    {
        int pad = Theme.S(c, 14), w = c.Width - pad * 2;
        TextRenderer.DrawText(g, "CACHE", Theme.FontSection, new Rectangle(pad, Theme.S(c, 10), w, Theme.S(c, 16)), Theme.TextMuted, Theme.LeftCenter);
        var s = _stats;
        TextRenderer.DrawText(g, $"Thumbnails: {s.ThumbsFiles} files · {UiFormat.FileSize(s.ThumbsBytes)}   ·   Cache total: {UiFormat.FileSize(s.CacheBytes)}", Theme.FontSmall, new Rectangle(pad, Theme.S(c, 34), w, Theme.S(c, 20)), Theme.Text, Theme.LeftCenter);
        int hintX = Theme.S(c, 160);
        TextRenderer.DrawText(g, "Clearing removes generated thumbnails and temporary work files; both are recreated automatically.", Theme.FontTiny, new Rectangle(hintX, Theme.S(c, 60), w - (hintX - pad), Theme.S(c, 36)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    // ------------------------------------------------------------------ Aktionen

    private void Browse()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose data folder (contains clips\\, library.db, config\\)", UseDescriptionForTitle = true, ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(_pathBox.Text) ? _pathBox.Text : (Directory.Exists(_currentDir) ? _currentDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _pathBox.Text = dlg.SelectedPath;
    }

    private void ClearCache()
    {
        var r = MessageBox.Show(this, "Clear cache (thumbnails and temporary work files)?\nThe clips themselves are not touched.", "Clear cache", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        long freed = StorageService.ClearCache(_currentDir);
        RefreshStats();
        _statusLabel.ForeColor = Theme.TextMuted;
        _statusLabel.Text = $"Cache cleared: {UiFormat.FileSize(freed)} freed. Thumbnails are regenerated when needed.";
        _host.LibraryPageControl?.ReloadFromLibrary();
        _host.SettingsPageControl?.UpdateStorageInfo();
    }

    private async Task RebuildCurrentAsync()
    {
        if (_busy) return;
        SetBusy(true, "Rebuilding index from the MKV files …");
        try
        {
            var progress = new Progress<SyncProgress>(p => _statusLabel.Text = $"Rebuilding index: {p.Done}/{p.Total} – {p.Current}");
            var res = await Task.Run(() => _host.Library.RebuildAsync(progress));
            RefreshStats();
            _statusLabel.ForeColor = res.Errors > 0 ? Theme.Amber : Theme.TextMuted;
            _statusLabel.Text = $"Index rebuilt: {res.TotalFiles} MKV file(s) read, {res.Errors} error(s).";
            _host.LibraryPageControl?.ReloadFromLibrary();
            _host.SettingsPageControl?.UpdateStorageInfo();
        }
        catch (Exception ex)
        {
            Log.Error("Rebuilding the index failed", ex);
            _statusLabel.ForeColor = Theme.Red;
            _statusLabel.Text = "Rebuilding the index failed: " + ex.Message;
        }
        finally { SetBusy(false, _statusLabel.Text); UpdateButtonStates(); }
    }

    private async Task UseFolderAsync()
    {
        if (_busy) return;
        string target = SafeFullPath(_pathBox.Text.Trim());
        if (target.Length == 0) return;
        bool same = string.Equals(target, SafeFullPath(_currentDir), StringComparison.OrdinalIgnoreCase);
        try
        {
            if (!same)
            {
                if (File.Exists(target)) { _statusLabel.ForeColor = Theme.Red; _statusLabel.Text = "The path is a file, not a folder."; return; }
                string? root = Path.GetPathRoot(target);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) { _statusLabel.ForeColor = Theme.Red; _statusLabel.Text = "The drive does not exist."; return; }
                Directory.CreateDirectory(target);
            }
        }
        catch (Exception ex) { _statusLabel.ForeColor = Theme.Red; _statusLabel.Text = "Invalid folder: " + ex.Message; return; }

        SetBusy(true, same ? "Rebuilding index …" : "Switching data folder and rebuilding index …");
        try
        {
            var (files, errors) = await Task.Run(async () =>
            {
                var lib = new LibraryService(target, _host.FfmpegPath, _host.FfprobePath);
                var res = await lib.RebuildAsync();
                return (res.TotalFiles, res.Errors);
            });
            ResultDataDir = target;
            _statusLabel.ForeColor = errors > 0 ? Theme.Amber : Theme.TextMuted;
            _statusLabel.Text = files == 0
                ? $"No MKV files found in {Path.Combine(target, "clips")}. The folder is now used as an empty library."
                : $"Data folder set to {target}: {files} MKV file(s) indexed, {errors} error(s).";
            if (files == 0 && !same)
            {
                var r = MessageBox.Show(this, $"No MKV files were found in:\n{Path.Combine(target, "clips")}\n\nUse this folder as the (empty) library anyway?", "Use folder", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) { ResultDataDir = null; SetBusy(false, "Cancelled."); return; }
            }
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("Switching data folder failed", ex);
            _statusLabel.ForeColor = Theme.Red;
            _statusLabel.Text = "Rebuilding the index failed: " + ex.Message;
            SetBusy(false, null);
        }
    }

    private async Task MoveAllAsync()
    {
        if (_busy) return;
        string target = SafeFullPath(_pathBox.Text.Trim());
        if (target.Length == 0) return;
        if (string.Equals(target, SafeFullPath(_currentDir), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            string? root = Path.GetPathRoot(target);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) { _statusLabel.ForeColor = Theme.Red; _statusLabel.Text = "The target drive does not exist."; return; }
            if (target.StartsWith(SafeFullPath(_currentDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                SafeFullPath(_currentDir).StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                _statusLabel.ForeColor = Theme.Red;
                _statusLabel.Text = "The target folder must not be inside the current data folder (or the other way round).";
                return;
            }
        }
        catch (Exception ex) { _statusLabel.ForeColor = Theme.Red; _statusLabel.Text = "Invalid folder: " + ex.Message; return; }

        var confirm = MessageBox.Show(this,
            $"Move all data to:\n{target}\n\nMoved: clips (MKVs), library.db, settings, logs and cache.\nThe old folder is deleted if it is empty afterwards. The index is rebuilt at the new location.",
            "Move data folder", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes) return;

        SetBusy(true, "Moving data …");
        var progress = new Progress<string>(s => { _statusLabel.Text = s; });
        try
        {
            var res = await StorageService.MoveDataFolderAsync(_currentDir, target, progress);
            if (!res.Success)
            {
                RefreshStats();
                _statusLabel.ForeColor = Theme.Red;
                _statusLabel.Text = "Move failed: " + (res.Error ?? "unknown error") + (res.Errors.Count > 0 ? " (" + res.Errors[0] + ")" : "");
                SetBusy(false, null);
                if (res.FilesMoved > 0) MessageBox.Show(this, "Some files were already moved to:\n" + target + "\n\nPlease check both folders before continuing.", "Move data folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetBusy(true, "Rebuilding index at the new location …");
            int files = 0, errors = 0;
            try
            {
                var lib = new LibraryService(target, _host.FfmpegPath, _host.FfprobePath);
                var rr = await lib.RebuildAsync();
                files = rr.TotalFiles; errors = rr.Errors;
            }
            catch (Exception ex) { Log.Error("Rebuilding the index after moving failed", ex); }
            ResultDataDir = target;
            _statusLabel.ForeColor = errors > 0 ? Theme.Amber : Theme.TextMuted;
            _statusLabel.Text = $"Moved {res.FilesMoved} file(s) ({UiFormat.FileSize(res.MovedBytes)}) to {target} – index rebuilt: {files} clip(s).";
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("Moving the data folder failed", ex);
            _statusLabel.ForeColor = Theme.Red;
            _statusLabel.Text = "Move failed: " + ex.Message;
            SetBusy(false, null);
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
