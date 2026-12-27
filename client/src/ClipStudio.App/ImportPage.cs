using System.Drawing.Drawing2D;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Medal-Import: Clips\ und/oder Edits\ einlesen, Remux oder komprimieren, Fortschritt + Abschluss-Checkup.</summary>
internal sealed class ImportPage : Panel
{
    private readonly MainForm _host;

    private readonly FlatButton _detectButton, _chooseFolderButton, _scanButton;
    private readonly FlatButton _startButton, _pauseButton, _resumeButton, _checkupButton, _cancelButton;
    private readonly ToggleSwitch _clipsToggle, _editsToggle;
    private readonly DropdownBox _modeBox, _presetBox, _codecBox, _encoderBox, _fpsBox, _scaleBox;
    private readonly NumericStepper _customBitrate;
    private readonly TextBox _logBox;

    private MedalInventory? _inventory;
    private string? _medalRoot;
    private string? _clipsJson;
    private bool _loading = true;
    private bool _scanning;
    private bool _importing;
    private bool _paused;
    private CancellationTokenSource? _importCts;
    private readonly ManualResetEventSlim _importPause = new(true);

    private string _statsLine = "No Medal inventory loaded yet.";
    private string _statusLine = "Ready.";
    private double _progress;
    private QualityAssessment _assessment = new() { Rating = QualityRating.Green, Text = "–" };

    private Rectangle _rSource, _rOptions, _rRight;

    public ImportPage(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;

        _detectButton = new FlatButton { Text = "Detect automatically", Icon = AppIcon.Refresh, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _detectButton.Click += async (_, _) => await DetectAndScanAsync(true);
        _chooseFolderButton = new FlatButton { Text = "Choose folder…", Icon = AppIcon.Folder, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _chooseFolderButton.Click += async (_, _) => await ChooseFolderAsync();
        _scanButton = new FlatButton { Text = "Scan inventory", Icon = AppIcon.Save, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall };
        _scanButton.Click += async (_, _) => await ScanCurrentAsync(true);

        _clipsToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = true };
        _editsToggle = new ToggleSwitch { BackColor = Theme.Card, Checked = true };
        _clipsToggle.CheckedChanged += (_, _) => OnSourceToggleChanged();
        _editsToggle.CheckedChanged += (_, _) => OnSourceToggleChanged();

        _modeBox = new DropdownBox { BackColor = Theme.Card };
        _modeBox.SetItems(["Compress (space-saving)", "Keep original (remux)"], 0);
        _presetBox = new DropdownBox { BackColor = Theme.Card };
        _presetBox.SetItems(["Space-saving", "Balanced (default)", "High quality", "Custom"], 1);
        _codecBox = new DropdownBox { BackColor = Theme.Card };
        _codecBox.SetItems(["H.264 (compatible)", "H.265 / HEVC", "AV1"], 1);
        _encoderBox = new DropdownBox { BackColor = Theme.Card };
        _encoderBox.SetItems(["Automatic", "Hardware", "Software"], 0);
        _fpsBox = new DropdownBox { BackColor = Theme.Card };
        _fpsBox.SetItems(["Auto (30/60)", "30 fps", "60 fps"], 0);
        _scaleBox = new DropdownBox { BackColor = Theme.Card };
        _scaleBox.SetItems(["Original (e.g. 1080p)", "max. 1080p", "max. 720p"], 0);
        _customBitrate = new NumericStepper { BackColor = Theme.Card, Minimum = 1, Maximum = 100, Step = 0.5, Unit = "", Format = "0.#" };
        _customBitrate.SetValueSilent(6);

        foreach (var c in new Control[] { _modeBox, _presetBox, _codecBox, _encoderBox, _fpsBox, _scaleBox })
            c.BackColor = Theme.Card;
        _modeBox.SelectedIndexChanged += (_, _) => OnOptionsChanged();
        _presetBox.SelectedIndexChanged += (_, _) => OnOptionsChanged();
        _codecBox.SelectedIndexChanged += (_, _) => OnOptionsChanged();
        _encoderBox.SelectedIndexChanged += (_, _) => OnOptionsChanged();
        _fpsBox.SelectedIndexChanged += (_, _) => OnOptionsChanged();
        _scaleBox.SelectedIndexChanged += (_, _) => OnOptionsChanged();
        _customBitrate.ValueChanged += (_, _) => OnOptionsChanged();

        _startButton = new FlatButton { Text = "Start import", Icon = AppIcon.Play, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Enabled = false };
        _startButton.Click += async (_, _) => await StartImportAsync();
        _pauseButton = new FlatButton { Text = "Pause", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Enabled = false };
        _pauseButton.Click += (_, _) => PauseImport();
        _resumeButton = new FlatButton { Text = "Resume", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Enabled = false };
        _resumeButton.Click += (_, _) => ResumeImport();
        _checkupButton = new FlatButton { Text = "Checkup", Icon = AppIcon.Check, IconSize = 13, Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Enabled = false };
        _checkupButton.Click += async (_, _) => await RunCheckupAsync(true);
        _cancelButton = new FlatButton { Text = "Cancel", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Card, Font = Theme.FontButtonSmall, Enabled = false };
        _cancelButton.Click += (_, _) => CancelImport();

        _logBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.TextMuted, BorderStyle = BorderStyle.FixedSingle,
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = Theme.FontTiny,
            WordWrap = false, TabStop = false
        };
        Theme.ApplyDarkScrollbars(_logBox);

        Controls.AddRange([_detectButton, _chooseFolderButton, _scanButton, _clipsToggle, _editsToggle, _modeBox, _presetBox, _codecBox,
            _encoderBox, _fpsBox, _scaleBox, _customBitrate, _startButton, _pauseButton, _resumeButton, _checkupButton, _cancelButton, _logBox]);

        _loading = false;
        UpdateButtons();
        RecomputeAssessment();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED – flicker-free cards and log box
            return cp;
        }
    }

    public bool IsImporting => _importing;

    /// <summary>Bricht einen laufenden Import ab (z. B. beim Schließen der App) – FFmpeg wird sofort beendet.</summary>
    public void CancelForClose()
    {
        if (!_importing) return;
        try { _importCts?.Cancel(); } catch { /* ignore */ }
        try { _importPause.Set(); } catch { /* ignore */ }
    }

    public void OnActivated()
    {
        if (_inventory == null && !_scanning && !_importing)
        {
            _ = DetectAndScanAsync(false);
        }
        UpdateButtons();
    }

    private void AppendLog(string text)
    {
        if (_logBox.IsDisposed) return;
        if (_logBox.TextLength > 30000) _logBox.Text = _logBox.Text[^15000..];
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}\r\n");
    }

    private void OnSourceToggleChanged()
    {
        if (_loading || _importing) return;
        if (_medalRoot != null) _ = ScanCurrentAsync(false);
    }

    private MedalImportOptions BuildOptions()
    {
        bool compress = _modeBox.SelectedIndex == 0;
        return new MedalImportOptions
        {
            Compress = compress,
            Codec = (VideoCodecKind)Math.Clamp(_codecBox.SelectedIndex, 0, 2),
            EncoderMode = (EncoderMode)Math.Clamp(_encoderBox.SelectedIndex, 0, 2),
            Preset = (QualityPreset)Math.Clamp(_presetBox.SelectedIndex, 0, 3),
            CustomBitrateMbps = (int)Math.Round(_customBitrate.Value),
            TargetHeight = _scaleBox.SelectedIndex switch { 1 => 1080, 2 => 720, _ => 0 },
            FpsMode = _fpsBox.SelectedIndex switch { 1 => 30, 2 => 60, _ => 0 },
            AudioBitrateKbps = 128
        };
    }

    private void OnOptionsChanged()
    {
        if (_loading) return;
        UpdateOptionControls();
        RecomputeAssessment();
    }

    private void UpdateOptionControls()
    {
        bool compress = _modeBox.SelectedIndex == 0;
        bool busy = _importing;
        _modeBox.Enabled = !busy;
        _presetBox.Enabled = compress && !busy;
        _codecBox.Enabled = compress && !busy;
        _encoderBox.Enabled = compress && !busy;
        _fpsBox.Enabled = compress && !busy;
        _scaleBox.Enabled = compress && !busy;
        _customBitrate.Enabled = compress && !busy && _presetBox.SelectedIndex == 3;
        _customBitrate.Invalidate();
    }

    private void RecomputeAssessment()
    {
        var o = BuildOptions();
        // Annahme für die Vorschau: 1080p @ 60 fps (typische Medal-Clips); bei 30 fps halbiert sich die Bitrate etwa.
        int fps = o.FpsMode == 30 ? 30 : 60;
        int w = 1920, h = o.TargetHeight > 0 && o.TargetHeight < 1080 ? (o.TargetHeight == 720 ? 1280 : 1920) : 1920;
        if (o.TargetHeight == 720) h = 720; else if (o.TargetHeight == 1080) h = 1080;
        if (o.FpsMode == 0 && false) { }
        double bitrate = QualityAdvisor.GetBitrateMbps(o.Codec, o.Preset, o.CustomBitrateMbps, w, h, fps);
        _assessment = QualityAdvisor.Evaluate(o.Codec, w, h, fps, bitrate, 128, AudioCodecKind.Aac, 300, 1);
        if (_modeBox.SelectedIndex == 1) _assessment = new QualityAssessment { Rating = QualityRating.Green, Text = "Keep original – no quality loss, size stays the same", VideoBitrateMbps = 0, TotalBitrateMbps = 0, GbPerMinute = 0, EstimatedRamMb = 0 };
        Invalidate();
    }

    private async Task ChooseFolderAsync()
    {
        // Startordner: bereits gewählter/detektierter Medal-Ordner, sonst "Videos" bzw. Benutzerprofil (kein fest verdrahteter Pfad).
        string? initial = _medalRoot;
        if (string.IsNullOrWhiteSpace(initial) || !Directory.Exists(initial))
        {
            string? last = _host.Settings.LastMedalFolder;
            string? detected = MedalDetector.Detect().MedalRoot;
            initial = !string.IsNullOrWhiteSpace(last) && Directory.Exists(last) ? last
                    : !string.IsNullOrWhiteSpace(detected) && Directory.Exists(detected) ? detected
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }
        if (string.IsNullOrWhiteSpace(initial) || !Directory.Exists(initial)) initial = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose the Medal folder (contains Clips\\ and Edits\\)",
            UseDescriptionForTitle = true,
            SelectedPath = initial
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _medalRoot = dlg.SelectedPath;
        _host.Settings.LastMedalFolder = _medalRoot;
        _host.MarkSettingsDirty();
        await ScanCurrentAsync(true);
    }

    private async Task DetectAndScanAsync(bool manual)
    {
        if (_scanning || _importing) return;
        _scanning = true;
        _statusLine = "Looking for Medal installation …";
        UpdateButtons();
        Invalidate();
        try
        {
            string? last = _host.Settings.LastMedalFolder;
            var det = await Task.Run(() => MedalDetector.Detect());
            _clipsJson = det.ClipsJsonPath;
            _medalRoot = det.MedalRoot;
            if (string.IsNullOrWhiteSpace(_medalRoot) && !string.IsNullOrWhiteSpace(last) && Directory.Exists(last)) _medalRoot = last;
            if (string.IsNullOrWhiteSpace(_medalRoot))
            {
                _statusLine = "Medal not found – please use “Choose folder…”.";
                _inventory = null;
                _scanning = false;
                UpdateButtons();
                Invalidate();
                if (manual) _host.SetToast("Medal was not found. Please choose the Medal folder.", ToastKind.Warning, 5);
                return;
            }
            _host.Settings.LastMedalFolder = _medalRoot;
            _host.MarkSettingsDirty();
        }
        catch (Exception ex)
        {
            _statusLine = "Medal detection failed: " + ex.Message;
            _scanning = false;
            UpdateButtons();
            Invalidate();
            return;
        }
        _scanning = false;
        await ScanCurrentAsync(manual);
    }

    private async Task ScanCurrentAsync(bool manual)
    {
        if (_scanning || _importing || string.IsNullOrWhiteSpace(_medalRoot)) return;
        _scanning = true;
        _statusLine = "Scanning Medal inventory (Clips/Edits + Medal library database) …";
        UpdateButtons();
        Invalidate();
        try
        {
            string root = _medalRoot!;
            bool clips = _clipsToggle.Checked, edits = _editsToggle.Checked;
            string? json = _clipsJson;
            var inv = await Task.Run(() => MedalInventoryScanner.Scan(root, clips, edits, json));
            _inventory = inv;
            _statsLine = $"Inventory: {inv.ClipsCount} clips ({UiFormat.FileSize(inv.ClipsBytes)}) · {inv.EditsCount} edits ({UiFormat.FileSize(inv.EditsBytes)}) · {inv.Entries.Count} importable";
            _statusLine = inv.ClipsJsonFound || inv.LibraryDbTitles > 0
                ? $"Inventory loaded ({inv.LibraryDbTitles} custom clip name(s) from Medal's library)."
                : "Inventory loaded (no Medal metadata – title/time from file names).";
            AppendLog($"Medal folder: {inv.MedalRoot}");
            AppendLog($"Inventory: {inv.ClipsCount} clips, {inv.EditsCount} edits, {inv.Entries.Count} entries ({inv.FileOnlyEntries} without metadata, {inv.LibraryDbTitles} custom names from Medal library). Metadata entries without Clips/Edits file: {inv.MetadataWithoutFile}.");
            foreach (var w in inv.Warnings) AppendLog("Note: " + w);
            if (manual) _host.SetToast($"Medal inventory: {inv.Entries.Count} clips ({UiFormat.FileSize(inv.ClipsBytes + inv.EditsBytes)}).", ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            Log.Error("Medal inventory could not be read", ex);
            _statusLine = "Inventory could not be read: " + ex.Message;
            AppendLog("ERROR: " + ex.Message);
        }
        finally
        {
            _scanning = false;
            UpdateButtons();
            Invalidate();
        }
    }

    private void UpdateButtons()
    {
        bool busy = _scanning || _importing;
        _detectButton.Enabled = !busy;
        _chooseFolderButton.Enabled = !busy;
        _scanButton.Enabled = !busy && !string.IsNullOrWhiteSpace(_medalRoot);
        _clipsToggle.Enabled = !_importing;
        _editsToggle.Enabled = !_importing;
        _startButton.Enabled = !busy && _inventory is { Entries.Count: > 0 } && (_clipsToggle.Checked || _editsToggle.Checked);
        _pauseButton.Enabled = _importing && !_paused;
        _resumeButton.Enabled = _importing && _paused;
        _cancelButton.Enabled = _importing;
        _checkupButton.Enabled = !busy && _inventory is { Entries.Count: > 0 };
        UpdateOptionControls();
        _host.Settings.LastMedalFolder = _medalRoot;
    }

    private void PauseImport()
    {
        if (!_importing || _paused) return;
        _paused = true;
        _importPause.Reset();
        _statusLine = "Paused – “Resume” continues the import (the current clip is finished first).";
        UpdateButtons();
        Invalidate();
    }

    private void ResumeImport()
    {
        if (!_importing || !_paused) return;
        _paused = false;
        _importPause.Set();
        _statusLine = "Import continues …";
        UpdateButtons();
        Invalidate();
    }

    private void CancelImport()
    {
        if (!_importing) return;
        _importCts?.Cancel();
        _importPause.Set();
        _statusLine = "Import will be cancelled after the current clip …";
        Invalidate();
    }

    private async Task StartImportAsync()
    {
        if (_importing || _scanning) return;
        var inv = _inventory;
        if (inv == null || inv.Entries.Count == 0)
        {
            _host.SetToast("No Medal inventory loaded.", ToastKind.Warning, 3);
            return;
        }
        if (_host.CapturePageControl != null && (_host.CapturePageControl.IsCapturing || _host.CapturePageControl.IsBusy))
        {
            _host.SetToast("Please stop the recording first – import (re-encode) needs CPU/GPU.", ToastKind.Warning, 5);
            return;
        }
        if (string.IsNullOrWhiteSpace(_host.FfmpegPath) || !File.Exists(_host.FfmpegPath) || string.IsNullOrWhiteSpace(_host.FfprobePath) || !File.Exists(_host.FfprobePath))
        {
            _host.SetToast("FFmpeg/ffprobe was not found – import not possible.", ToastKind.Error, 6);
            return;
        }
        var options = BuildOptions();
        _importing = true;
        _paused = false;
        _importPause.Set();
        _importCts = new CancellationTokenSource();
        var token = _importCts.Token;
        UpdateButtons();
        _progress = 0;
        RecomputeAssessment();
        AppendLog(options.Compress
            ? $"Starting import: {inv.Entries.Count} entries, compressing ({QualityAdvisor.CodecDisplayName(options.Codec)}, {QualityAdvisor.PresetDisplayName(options.Preset)})."
            : $"Starting import: {inv.Entries.Count} entries, keeping original (remux).");
        int done = 0, imported = 0, skipped = 0, failed = 0;
        bool canceled = false;
        try
        {
            for (int idx = 0; idx < inv.Entries.Count; idx++)
            {
                if (token.IsCancellationRequested) { canceled = true; break; }
                try { _importPause.Wait(token); } catch (OperationCanceledException) { canceled = true; break; }
                var entry = inv.Entries[idx];
                _statusLine = $"Importing {idx + 1}/{inv.Entries.Count}: {entry.Title} ({entry.FileName}){(options.Compress ? " – compressing …" : " – remuxing …")}";
                Invalidate();
                var outcome = await MedalImportService.ImportOneAsync(entry, options, _host.Library, _host.FfmpegPath, _host.FfprobePath, token);
                done++;
                if (outcome.Status == MedalImportStatus.Imported)
                {
                    imported++;
                    _host.OnClipCreated(outcome.Clip);
                    int n = imported;
                    if (n <= 8 || n % 10 == 0) AppendLog($"OK: {entry.RecordedAtLocal:yyyy-MM-dd HH:mm} | {entry.Title} -> {outcome.Clip!.FileName} ({UiFormat.FileSize(outcome.Clip.SizeBytes)})");
                }
                else if (outcome.Status == MedalImportStatus.Skipped) skipped++;
                else { failed++; AppendLog($"ERROR: {entry.FileName} – {outcome.Message}"); }
                _progress = done / (double)inv.Entries.Count;
                if (done % 5 == 0)
                {
                    _host.LibraryPageControl?.ReloadFromLibrary();
                    _host.SettingsPageControl?.UpdateStorageInfo();
                    _host.UpdateFreeSpace();
                }
                Invalidate();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Import loop aborted", ex);
            AppendLog("ERROR: " + ex.Message);
        }
        finally
        {
            _importing = false;
            _importPause.Set();
            _importCts?.Dispose();
            _importCts = null;
            _host.LibraryPageControl?.ReloadFromLibrary();
            _host.SettingsPageControl?.UpdateStorageInfo();
            _host.UpdateFreeSpace();
        }
        _statusLine = canceled
            ? $"Import cancelled: {imported} imported, {skipped} skipped, {failed} failed."
            : $"Import finished: {imported} imported, {skipped} skipped, {failed} failed.";
        AppendLog(_statusLine);
        UpdateButtons();
        Invalidate();
        _host.SetToast(_statusLine, failed > 0 || canceled ? ToastKind.Warning : ToastKind.Info, 5);
        if (imported > 0 || skipped > 0 || canceled)
        {
            await RunCheckupAsync(false, token: CancellationToken.None);
        }
    }

    private async Task RunCheckupAsync(bool manual, CancellationToken token = default)
    {
        var inv = _inventory;
        if (inv == null || inv.Entries.Count == 0) return;
        if (_importing && manual) return;
        _statusLine = "Checkup: comparing Medal inventory with the library …";
        _checkupButton.Enabled = false;
        Invalidate();
        try
        {
            var report = await Task.Run(() => MedalImportService.CheckAsync(inv, _host.Library, token));
            AppendLog($"CHECKUP: {report.Found} of {report.Expected} clips present in the new format, {report.Missing} missing.");
            if (report.MissingEntries.Count > 0)
            {
                foreach (var m in report.MissingEntries.Take(15)) AppendLog("   missing: " + m.RelativePath + " (" + m.Title + ")");
                if (report.MissingEntries.Count > 15) AppendLog($"   … and {report.MissingEntries.Count - 15} more missing clips.");
            }
            else
            {
                AppendLog("   All expected Medal clips are present as valid master MKVs in the library.");
            }
            _statusLine = $"Checkup: {report.Found}/{report.Expected} imported, {report.Missing} missing.";
            if (manual) _host.SetToast(_statusLine, report.Missing > 0 ? ToastKind.Warning : ToastKind.Info, 5);
        }
        catch (Exception ex)
        {
            Log.Error("Medal checkup failed", ex);
            _statusLine = "Checkup failed: " + ex.Message;
            AppendLog("ERROR checkup: " + ex.Message);
        }
        finally
        {
            UpdateButtons();
            Invalidate();
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_detectButton is null) return;
        int pad = Theme.S(this, 16), top = Theme.S(this, 4), leftW = Theme.S(this, 504), gap = Theme.S(this, 14);
        int bottom = Height - Theme.S(this, 4);
        _rSource = new Rectangle(pad, top, leftW, Theme.S(this, 220));
        _rOptions = new Rectangle(pad, top + _rSource.Height + Theme.S(this, 8), leftW, Math.Max(Theme.S(this, 220), bottom - (top + _rSource.Height + Theme.S(this, 8))));
        int rx = pad + leftW + gap;
        _rRight = new Rectangle(rx, top, Math.Max(Theme.S(this, 400), Width - pad - rx), bottom - top);

        Rectangle In(Rectangle card, int x, int y, int w, int h) => new(card.X + Theme.S(this, x), card.Y + Theme.S(this, y), Theme.S(this, w), Theme.S(this, h));
        _detectButton.Bounds = In(_rSource, 14, 56, 160, 32);
        _chooseFolderButton.Bounds = In(_rSource, 182, 56, 150, 32);
        _clipsToggle.Bounds = In(_rSource, 14, 99, 36, 20);
        _editsToggle.Bounds = In(_rSource, 14, 127, 36, 20);
        _scanButton.Bounds = In(_rSource, 14, 174, 170, 34);

        _modeBox.Bounds = In(_rOptions, 76, 36, 204, 27);
        _presetBox.Bounds = In(_rOptions, 330, 36, 160, 27);
        _codecBox.Bounds = In(_rOptions, 54, 70, 106, 27);
        _encoderBox.Bounds = In(_rOptions, 222, 70, 128, 27);
        _fpsBox.Bounds = In(_rOptions, 386, 70, 104, 27);
        _customBitrate.Bounds = In(_rOptions, 60, 104, 124, 27);
        _scaleBox.Bounds = In(_rOptions, 308, 104, 182, 27);

        _startButton.Bounds = In(_rRight, 14, 92, 122, 34);
        _pauseButton.Bounds = In(_rRight, 142, 92, 68, 34);
        _resumeButton.Bounds = In(_rRight, 216, 92, 68, 34);
        _checkupButton.Bounds = In(_rRight, 290, 92, 94, 34);
        _cancelButton.Bounds = In(_rRight, 390, 92, 86, 34);
        int logTop = 136;
        _logBox.Bounds = In(_rRight, 14, logTop, _rRight.Width - Theme.S(this, 28), Math.Max(Theme.S(this, 80), _rRight.Height - Theme.S(this, logTop) - Theme.S(this, 14)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_rSource.Width == 0) return;

        DrawCard(g, _rSource, "MEDAL IMPORT (CLIPS\\ + EDITS\\ ONLY)");
        DrawCard(g, _rOptions, "IMPORT MODE");
        DrawCard(g, _rRight, "PROGRESS & CHECKUP");

        // Quellenkarte
        string metaText = _inventory == null ? "" : _inventory.ClipsJsonFound ? "  ·  clips.json found" : _inventory.LibraryDbTitles > 0 ? $"  ·  Medal library: {_inventory.LibraryDbTitles} custom name(s)" : "  ·  no Medal metadata";
        string rootText = string.IsNullOrWhiteSpace(_medalRoot) ? "No Medal folder detected – detect automatically or choose a folder." : _medalRoot + metaText;
        TextRenderer.DrawText(g, rootText, Theme.FontSmall, new Rectangle(_rSource.X + Theme.S(this, 14), _rSource.Y + Theme.S(this, 31), _rSource.Width - Theme.S(this, 28), Theme.S(this, 18)), Theme.TextMuted, Theme.LeftCenter);
        DrawCheckLabel(g, _rSource, 14, 93, _clipsToggle.Checked, "Clips\\  (raw clips, e.g. Valorant, Minecraft, Screen Recording)");
        DrawCheckLabel(g, _rSource, 14, 121, _editsToggle.Checked, "Edits\\  (finished edited exports)");
        TextRenderer.DrawText(g, _statsLine, Theme.FontTiny, new Rectangle(_rSource.X + Theme.S(this, 14), _rSource.Y + Theme.S(this, 150), _rSource.Width - Theme.S(this, 28), Theme.S(this, 18)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, _scanning ? "Reading inventory …" : (_medalRoot == null ? "" : "Top Clips (copies), editor\\ (drafts) and Imported are ignored."), Theme.FontTiny, new Rectangle(_rSource.X + Theme.S(this, 192), _rSource.Y + Theme.S(this, 174), _rSource.Width - Theme.S(this, 206), Theme.S(this, 34)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

        // Optionskarte
        int ox = _rOptions.X, oy = _rOptions.Y;
        void L(string t, int x, int y, int w, int h = 27) => TextRenderer.DrawText(g, t, Theme.FontSmall, new Rectangle(ox + Theme.S(this, x), oy + Theme.S(this, y), Theme.S(this, w), Theme.S(this, h)), Theme.TextMuted, Theme.LeftCenter);
        L("Mode", 14, 36, 62);
        L("Preset", 288, 36, 40);
        L("Codec", 14, 70, 40);
        L("Encoder", 168, 70, 52);
        L("FPS", 358, 70, 26);
        L("Bitrate", 14, 104, 46);
        L("Mbit/s", 188, 104, 46);
        L("Resolution", 240, 104, 66);

        Color col = _assessment.Rating switch { QualityRating.Green => Theme.Green, QualityRating.Yellow => Theme.Amber, _ => Theme.Red };
        bool compress = _modeBox.SelectedIndex == 0;
        int ty = 146;
        if (_modeBox.SelectedIndex == 1)
        {
            TextRenderer.DrawText(g, "KEEP ORIGINAL (REMUX) – fast, lossless, same file size", Theme.FontLabel, new Rectangle(ox + Theme.S(this, 40), oy + Theme.S(this, ty), _rOptions.Width - Theme.S(this, 54), Theme.S(this, 20)), Theme.Green, Theme.LeftCenter);
            TextRenderer.DrawText(g, "MP4 → MKV without re-encoding; Medal title, date and original file name are stored as MKV tags.", Theme.FontSmall, new Rectangle(ox + Theme.S(this, 40), oy + Theme.S(this, ty + 20), _rOptions.Width - Theme.S(this, 54), Theme.S(this, 18)), Theme.TextMuted, Theme.LeftCenter);
        }
        else
        {
            float dot = Theme.F(this, 13f);
            float dx = ox + Theme.S(this, 17), dy = oy + Theme.S(this, ty + 3);
            using (var glow = new SolidBrush(Theme.Alpha(col, 46))) g.FillEllipse(glow, dx - Theme.S(this, 4), dy - Theme.S(this, 4), dot + Theme.S(this, 8), dot + Theme.S(this, 8));
            using (var db = new SolidBrush(col)) g.FillEllipse(db, dx, dy, dot, dot);
            string word = _assessment.Rating switch { QualityRating.Green => "REASONABLE", QualityRating.Yellow => "BORDERLINE", _ => "NOT RECOMMENDED" };
            TextRenderer.DrawText(g, $"{word} – {_assessment.Text}", Theme.FontLabel, new Rectangle(ox + Theme.S(this, 40), oy + Theme.S(this, ty), _rOptions.Width - Theme.S(this, 54), Theme.S(this, 20)), col, Theme.LeftCenter);
            TextRenderer.DrawText(g, _assessment.Summary + "  (reference 1080p; source FPS are preserved as 30/60)", Theme.FontSmall, new Rectangle(ox + Theme.S(this, 40), oy + Theme.S(this, ty + 20), _rOptions.Width - Theme.S(this, 54), Theme.S(this, 18)), Theme.Text, Theme.LeftCenter);
        }
        TextRenderer.DrawText(g, "Title, recording time, Medal UUID and original file name are written as tags into the master MKV.", Theme.FontTiny, new Rectangle(ox + Theme.S(this, 14), oy + Theme.S(this, 190), _rOptions.Width - Theme.S(this, 28), Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Already imported clips are skipped (MEDAL_SOURCE_ID). Originals stay untouched – delete only in Medal.", Theme.FontTiny, new Rectangle(ox + Theme.S(this, 14), oy + Theme.S(this, 208), _rOptions.Width - Theme.S(this, 28), Theme.S(this, 16)), Theme.TextDim, Theme.LeftCenter);

        // Rechte Karte
        int rx = _rRight.X, ry = _rRight.Y, rw = _rRight.Width;
        TextRenderer.DrawText(g, _statsLine, Theme.FontSmall, new Rectangle(rx + Theme.S(this, 14), ry + Theme.S(this, 31), rw - Theme.S(this, 28), Theme.S(this, 18)), Theme.TextMuted, Theme.LeftCenter);
        var barRect = new RectangleF(rx + Theme.S(this, 14), ry + Theme.S(this, 55), rw - Theme.S(this, 28), Theme.S(this, 6));
        Theme.FillRound(g, Theme.Input, barRect, barRect.Height / 2f);
        if (_progress > 0.001f)
        {
            var state = g.Save();
            using (var clipPath = Theme.RoundRect(barRect, barRect.Height / 2f))
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                float fw = Math.Max(barRect.Height, barRect.Width * (float)Math.Clamp(_progress, 0, 1));
                using var grad = new LinearGradientBrush(new RectangleF(barRect.X, barRect.Y, Math.Max(2, barRect.Width), barRect.Height), Theme.Accent, Theme.Blend(Theme.Accent, Color.White, 0.25f), 0f);
                g.FillRectangle(grad, new RectangleF(barRect.X, barRect.Y, fw, barRect.Height));
            }
            g.Restore(state);
        }
        TextRenderer.DrawText(g, _statusLine, Theme.FontTiny, new Rectangle(rx + Theme.S(this, 14), ry + Theme.S(this, 67), rw - Theme.S(this, 28), Theme.S(this, 18)), _importing ? (_paused ? Theme.Amber : Theme.Text) : Theme.TextMuted, Theme.LeftCenter);
    }

    private void DrawCard(Graphics g, Rectangle r, string header)
    {
        var rect = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
        float radius = Theme.S(this, 16);
        using (var path = Theme.RoundRect(rect, radius))
        {
            using var fill = new SolidBrush(Theme.Card);
            g.FillPath(fill, path);
            using var pen = new Pen(Theme.Border, 1f);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, header, Theme.FontSection, new Rectangle(r.X + Theme.S(this, 14), r.Y + Theme.S(this, 10), r.Width - Theme.S(this, 28), Theme.S(this, 16)), Theme.TextMuted, Theme.LeftCenter);
    }

    private void DrawCheckLabel(Graphics g, Rectangle card, int x, int y, bool on, string text)
    {
        Color col = on && !_importing ? Theme.Text : Theme.TextMuted;
        TextRenderer.DrawText(g, text, Theme.FontSmall, new Rectangle(card.X + Theme.S(this, x + 42), card.Y + Theme.S(this, y - 3), card.Width - Theme.S(this, x + 56), Theme.S(this, 26)), col, Theme.LeftCenter);
    }
}
