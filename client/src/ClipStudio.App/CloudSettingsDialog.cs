using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Cloud mode configuration: server URLs, device token, sync, local retention policy and queue/storage actions.</summary>
internal sealed class CloudSettingsDialog : Form
{
    private readonly MainForm _host;

    private readonly ToggleSwitch _enable, _preferLan, _lanUploads, _autoUpload, _onlyLan, _showToken;
    private readonly TextBox _publicUrl, _lanUrl, _tokenBox, _deviceName, _daysBox, _maxGbBox, _cacheGbBox;
    private readonly DropdownBox _retentionBox;
    private readonly FlatButton _testButton, _uploadAllButton, _freeUpButton, _clearCacheButton, _retryButton, _saveButton, _closeButton;
    private readonly Label _connStatus, _statusLabel, _errorLabel;
    private readonly ToolTip _tips = new() { AutoPopDelay = 8000, InitialDelay = 350, ShowAlways = true };

    private bool _loading;
    private bool _testing;
    private bool _busy;

    public CloudSettingsDialog(MainForm host)
    {
        _host = host;
        AutoScaleMode = AutoScaleMode.None;
        Text = "ClipStudio – Cloud settings";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(Theme.S(this, 780), Theme.S(this, 606));
        try { Icon = host.Icon; } catch { /* ignore */ }

        var title = MakeLabel("Cloud settings", Theme.FontBig, Theme.Text);
        var sub = MakeLabel("Two-medium library: clips on this PC + clips on your ClipStudio Cloud server, shown in one library.", Theme.FontSmall, Theme.TextMuted);

        var headConnection = MakeLabel("CONNECTION", Theme.FontSection, Theme.TextMuted);
        var headRetention = MakeLabel("LOCAL RETENTION POLICY", Theme.FontSection, Theme.TextMuted);
        var headQueue = MakeLabel("QUEUE & STORAGE", Theme.FontSection, Theme.TextMuted);

        _enable = MakeToggle();
        _enable.CheckedChanged += (_, _) => { if (!_loading) { _host.Settings.Cloud.Enabled = _enable.Checked; Invalidate(); } };
        _preferLan = MakeToggle();
        _lanUploads = MakeToggle();
        _autoUpload = MakeToggle();
        _onlyLan = MakeToggle();
        _showToken = MakeToggle();
        _showToken.CheckedChanged += (_, _) => { if (_tokenBox != null) _tokenBox.PasswordChar = _showToken.Checked ? '\0' : '●'; };

        _publicUrl = MakeTextBox();
        _lanUrl = MakeTextBox();
        _tokenBox = MakeTextBox();
        _tokenBox.PasswordChar = '●';
        _tokenBox.MaxLength = 200;
        _deviceName = MakeTextBox();
        _deviceName.MaxLength = 80;
        _daysBox = MakeTextBox();
        _daysBox.MaxLength = 5;
        _maxGbBox = MakeTextBox();
        _maxGbBox.MaxLength = 6;
        _cacheGbBox = MakeTextBox();
        _cacheGbBox.MaxLength = 6;

        _retentionBox = new DropdownBox { BackColor = Theme.Card };
        _retentionBox.SetItems(["Keep everything", "Keep last N days", "Keep up to N GB", "Cloud only (evict after verified upload)"], 0);

        _testButton = MakeButton("Test connection", AppIcon.Refresh, ButtonStyle.Dark);
        _testButton.Click += async (_, _) => await TestConnectionAsync();
        _uploadAllButton = MakeButton("Upload all local clips", AppIcon.Save, ButtonStyle.Dark);
        _uploadAllButton.Click += (_, _) => UploadAll();
        _freeUpButton = MakeButton("Free up local space…", AppIcon.Folder, ButtonStyle.Dark);
        _freeUpButton.Click += async (_, _) => await FreeUpAsync();
        _clearCacheButton = MakeButton("Clear playback cache", AppIcon.Refresh, ButtonStyle.Dark);
        _clearCacheButton.Click += (_, _) => ClearPlaybackCache();
        _retryButton = MakeButton("Retry queue now", AppIcon.Refresh, ButtonStyle.Dark);
        _retryButton.Click += (_, _) => RetryQueue();

        _saveButton = MakeButton("Save", AppIcon.Check, ButtonStyle.Primary);
        _saveButton.Click += (_, _) => SaveSettings();
        _closeButton = MakeButton("Close", AppIcon.Check, ButtonStyle.Ghost);
        _closeButton.Click += (_, _) => Close();

        _connStatus = MakeLabel(string.Empty, Theme.FontSmall, Theme.TextMuted);
        _statusLabel = MakeLabel(string.Empty, Theme.FontSmall, Theme.TextMuted);
        _errorLabel = MakeLabel(string.Empty, Theme.FontSmall, Theme.Red);

        Controls.AddRange([
            title, sub, headConnection, headRetention, headQueue,
            _enable, _preferLan, _lanUploads, _autoUpload, _onlyLan, _showToken,
            _publicUrl, _lanUrl, _tokenBox, _deviceName, _daysBox, _maxGbBox, _cacheGbBox, _retentionBox,
            _testButton, _uploadAllButton, _freeUpButton, _clearCacheButton, _retryButton, _saveButton, _closeButton,
            _connStatus, _statusLabel, _errorLabel
        ]);
        // Descriptive labels painted in OnPaint to keep the control tree small.

        _tips.SetToolTip(_enable, "Enable the two-medium library (This PC + Cloud)");
        _tips.SetToolTip(_preferLan, "Use the LAN URL when it is reachable; fall back to the public URL otherwise");
        _tips.SetToolTip(_lanUploads, "Upload over the LAN URL when available (faster); otherwise uploads use the public URL");
        _tips.SetToolTip(_onlyLan, "Only upload while the LAN URL is reachable (never over the internet)");
        _tips.SetToolTip(_tokenBox, "Device token from the web UI (Devices → Add device). Stored encrypted with Windows DPAPI for this user.");
        _tips.SetToolTip(_showToken, "Show the device token while editing");

        LoadFromSettings();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RefreshStatus();
    }

    private static Label MakeLabel(string text, Font font, Color color) => new()
    {
        Text = text, Font = font, ForeColor = color, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, UseMnemonic = false
    };

    private static ToggleSwitch MakeToggle() => new() { BackColor = Theme.Bg };

    private static TextBox MakeTextBox() => new()
    {
        BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase
    };

    private static FlatButton MakeButton(string text, AppIcon icon, ButtonStyle style) => new()
    {
        Text = text, Icon = icon, IconSize = 13, Style = style, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall
    };

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_enable is null || _publicUrl is null || _testButton is null || _statusLabel is null || _saveButton is null || _connStatus is null) return;
        int pad = Theme.S(this, 20);
        int colL = pad, colR = Theme.S(this, 404), colW = Theme.S(this, 356);
        int lx = colL + Theme.S(this, 6), lw = colW - Theme.S(this, 12);

        // header
        SetBoundsSafe(FindLabel(0), pad, Theme.S(this, 12), Theme.S(this, 600), Theme.S(this, 28));
        SetBoundsSafe(FindLabel(1), pad, Theme.S(this, 40), ClientSize.Width - pad * 2, Theme.S(this, 18));
        SetBoundsSafe(FindLabel(2), colL, Theme.S(this, 64), colW, Theme.S(this, 16));
        SetBoundsSafe(FindLabel(3), colR, Theme.S(this, 64), colW, Theme.S(this, 16));
        SetBoundsSafe(FindLabel(4), colR, Theme.S(this, 228), colW, Theme.S(this, 16));

        int y = Theme.S(this, 86);
        _enable.Bounds = new Rectangle(lx, y + Theme.S(this, 1), Theme.S(this, 36), Theme.S(this, 20));
        y += Theme.S(this, 28);
        _publicUrl.Bounds = new Rectangle(lx, y + Theme.S(this, 16), lw, Theme.S(this, 27));
        y += Theme.S(this, 48);
        _lanUrl.Bounds = new Rectangle(lx, y + Theme.S(this, 16), lw, Theme.S(this, 27));
        y += Theme.S(this, 49);
        _preferLan.Bounds = new Rectangle(lx, y, Theme.S(this, 36), Theme.S(this, 20)); y += Theme.S(this, 26);
        _lanUploads.Bounds = new Rectangle(lx, y, Theme.S(this, 36), Theme.S(this, 20)); y += Theme.S(this, 26);
        _autoUpload.Bounds = new Rectangle(lx, y, Theme.S(this, 36), Theme.S(this, 20)); y += Theme.S(this, 26);
        _onlyLan.Bounds = new Rectangle(lx, y, Theme.S(this, 36), Theme.S(this, 20)); y += Theme.S(this, 30);
        _tokenBox.Bounds = new Rectangle(lx, y + Theme.S(this, 16), lw - Theme.S(this, 94), Theme.S(this, 27));
        _showToken.Bounds = new Rectangle(lx + lw - Theme.S(this, 44), y + Theme.S(this, 19), Theme.S(this, 36), Theme.S(this, 20));
        y += Theme.S(this, 47);
        _deviceName.Bounds = new Rectangle(lx, y + Theme.S(this, 16), lw, Theme.S(this, 27));
        y += Theme.S(this, 48);
        _testButton.Bounds = new Rectangle(lx, y, Theme.S(this, 140), Theme.S(this, 32));
        y += Theme.S(this, 40);
        _connStatus.Bounds = new Rectangle(lx, y, lw, Theme.S(this, 54));

        // Right column: retention
        int ry = Theme.S(this, 86);
        _retentionBox.Bounds = new Rectangle(colR + Theme.S(this, 6), ry, colW - Theme.S(this, 12), Theme.S(this, 28));
        ry += Theme.S(this, 40);
        int fieldW = Theme.S(this, 104);
        _daysBox.Bounds = new Rectangle(colR + Theme.S(this, 6), ry + Theme.S(this, 16), fieldW, Theme.S(this, 27));
        _maxGbBox.Bounds = new Rectangle(colR + Theme.S(this, 6) + fieldW + Theme.S(this, 12), ry + Theme.S(this, 16), fieldW, Theme.S(this, 27));
        _cacheGbBox.Bounds = new Rectangle(colR + Theme.S(this, 6) + (fieldW + Theme.S(this, 12)) * 2, ry + Theme.S(this, 16), fieldW, Theme.S(this, 27));

        // Queue & storage
        int qy = Theme.S(this, 250);
        _statusLabel.Bounds = new Rectangle(colR + Theme.S(this, 6), qy, colW - Theme.S(this, 12), Theme.S(this, 144));
        int by = Theme.S(this, 404);
        int bw = (colW - Theme.S(this, 12) - Theme.S(this, 8)) / 2;
        _uploadAllButton.Bounds = new Rectangle(colR + Theme.S(this, 6), by, bw, Theme.S(this, 32));
        _freeUpButton.Bounds = new Rectangle(colR + Theme.S(this, 6) + bw + Theme.S(this, 8), by, bw, Theme.S(this, 32));
        by += Theme.S(this, 40);
        _clearCacheButton.Bounds = new Rectangle(colR + Theme.S(this, 6), by, bw, Theme.S(this, 32));
        _retryButton.Bounds = new Rectangle(colR + Theme.S(this, 6) + bw + Theme.S(this, 8), by, bw, Theme.S(this, 32));

        // Bottom bar
        _errorLabel.Bounds = new Rectangle(pad, Theme.S(this, 548), ClientSize.Width - pad * 2 - Theme.S(this, 250), Theme.S(this, 20));
        _closeButton.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 100), Theme.S(this, 554), Theme.S(this, 100), Theme.S(this, 36));
        _saveButton.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 220), Theme.S(this, 554), Theme.S(this, 112), Theme.S(this, 36));
    }

    private void SetBoundsSafe(Label? label, int x, int y, int w, int h)
    {
        if (label != null) label.Bounds = new Rectangle(x, y, w, h);
    }

    private Label? FindLabel(int index)
    {
        int n = 0;
        foreach (Control c in Controls)
        {
            if (c is Label l && l != _connStatus && l != _statusLabel && l != _errorLabel)
            {
                if (n == index) return l;
                n++;
            }
        }
        return null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_enable is null || _publicUrl is null) return;
        int lx = Theme.S(this, 26);
        void L(string t, int x, int y, Color color, Font? font = null)
            => TextRenderer.DrawText(e.Graphics, t, font ?? Theme.FontSmall, new Rectangle(x, y, Theme.S(this, 360), Theme.S(this, 18)), color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        void Hint(string t, int x, int y, int w) => TextRenderer.DrawText(e.Graphics, t, Theme.FontTiny, new Rectangle(x, y, w, Theme.S(this, 16)), Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        int tx = lx + Theme.S(this, 44);
        L("Enable cloud mode", tx, _enable.Top - Theme.S(this, 2), Theme.Text);
        L("Public URL (HTTPS behind your reverse proxy, used for share links)", lx, _publicUrl.Top - Theme.S(this, 18), Theme.TextMuted);
        L("LAN URL (optional, preferred for API/streaming/upload)", lx, _lanUrl.Top - Theme.S(this, 18), Theme.TextMuted);
        L("Prefer LAN URL when reachable (public URL as fallback)", tx, _preferLan.Top - Theme.S(this, 2), Theme.Text);
        L("Use LAN URL for uploads when available", tx, _lanUploads.Top - Theme.S(this, 2), Theme.Text);
        L("Upload new clips automatically (F9 saves and Medal imports)", tx, _autoUpload.Top - Theme.S(this, 2), Theme.Text);
        L("Upload only on LAN (never upload over the internet)", tx, _onlyLan.Top - Theme.S(this, 2), Theme.Text);
        L("Device token (from the web UI: Devices → Add device)", lx, _tokenBox.Top - Theme.S(this, 18), Theme.TextMuted);
        L("Show", lx + _tokenBox.Width + Theme.S(this, 4), _showToken.Top - Theme.S(this, 2), Theme.TextDim, Theme.FontTiny);
        L("Device name (shown in the web UI)", lx, _deviceName.Top - Theme.S(this, 18), Theme.TextMuted);

        int rx = Theme.S(this, 410);
        int rw = Theme.S(this, 344);
        TextRenderer.DrawText(e.Graphics, "Applies only to clips verified in the cloud with matching SHA-256. Pinned clips, pending uploads and queued renames are never evicted.",
            Theme.FontTiny, new Rectangle(rx, Theme.S(this, 184), rw, Theme.S(this, 36)), Theme.TextDim,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        Hint("Retention days", _daysBox.Left, _daysBox.Top - Theme.S(this, 16), _daysBox.Width);
        Hint("Max local GB", _maxGbBox.Left, _maxGbBox.Top - Theme.S(this, 16), _maxGbBox.Width);
        Hint("Playback cache GB", _cacheGbBox.Left, _cacheGbBox.Top - Theme.S(this, 16), _cacheGbBox.Width);
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = _host.Settings.Cloud;
        _enable.SetCheckedSilent(s.Enabled);
        _publicUrl.Text = s.PublicUrl;
        _lanUrl.Text = s.LanUrl;
        _preferLan.SetCheckedSilent(s.UseLanPreferentially);
        _lanUploads.SetCheckedSilent(s.UseLanForUploads);
        _autoUpload.SetCheckedSilent(s.UploadAuto);
        _onlyLan.SetCheckedSilent(s.UploadOnlyOnLan);
        _tokenBox.Text = CloudToken.Unprotect(s.DeviceToken);
        _deviceName.Text = s.DeviceName;
        _daysBox.Text = s.RetentionDays.ToString();
        _maxGbBox.Text = s.RetentionMaxGb.ToString();
        _cacheGbBox.Text = s.CacheMaxGb.ToString();
        int mode = s.RetentionMode switch { "days" => 1, "maxGb" => 2, "cloudOnly" => 3, _ => 0 };
        _retentionBox.SelectIndexSilent(mode);
        _loading = false;
        RefreshStatus();
    }

    private CloudSettings BuildCandidate(out string? error)
    {
        error = null;
        string pub = _publicUrl.Text.Trim();
        string lan = _lanUrl.Text.Trim();
        string token = _tokenBox.Text.Trim();
        if (pub.Length > 0 && !IsHttpUrl(pub)) { error = "Public URL must start with http:// or https://."; return _host.Settings.Cloud; }
        if (lan.Length > 0 && !IsHttpUrl(lan)) { error = "LAN URL must start with http:// or https://."; return _host.Settings.Cloud; }
        if (_enable.Checked && pub.Length == 0 && lan.Length == 0) { error = "Enter a public and/or LAN URL."; return _host.Settings.Cloud; }
        if (_enable.Checked && token.Length == 0) { error = "Enter the device token (create one in the web UI under Devices)."; return _host.Settings.Cloud; }
        if (!int.TryParse(_daysBox.Text.Trim(), out int days) || days < 1 || days > 3650) { error = "Retention days must be a number between 1 and 3650."; return _host.Settings.Cloud; }
        if (!int.TryParse(_maxGbBox.Text.Trim(), out int maxGb) || maxGb < 1 || maxGb > 100000) { error = "Max local GB must be a number between 1 and 100000."; return _host.Settings.Cloud; }
        if (!int.TryParse(_cacheGbBox.Text.Trim(), out int cacheGb) || cacheGb < 1 || cacheGb > 100000) { error = "Playback cache GB must be a number between 1 and 100000."; return _host.Settings.Cloud; }
        return new CloudSettings
        {
            Enabled = _enable.Checked,
            PublicUrl = pub,
            LanUrl = lan,
            UseLanPreferentially = _preferLan.Checked,
            UseLanForUploads = _lanUploads.Checked,
            DeviceToken = CloudToken.Protect(token),
            DeviceName = string.IsNullOrWhiteSpace(_deviceName.Text) ? Environment.MachineName : _deviceName.Text.Trim(),
            UploadAuto = _autoUpload.Checked,
            UploadOnlyOnLan = _onlyLan.Checked,
            RetentionMode = _retentionBox.SelectedIndex switch { 1 => "days", 2 => "maxGb", 3 => "cloudOnly", _ => "keepAll" },
            RetentionDays = days,
            RetentionMaxGb = maxGb,
            CacheMaxGb = cacheGb
        };
    }

    private static bool IsHttpUrl(string s) => Uri.TryCreate(s, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private void SaveSettings()
    {
        _errorLabel.Text = string.Empty;
        var candidate = BuildCandidate(out var error);
        if (error != null)
        {
            _errorLabel.Text = error;
            _errorLabel.ForeColor = Theme.Red;
            return;
        }
        candidate.Normalize();
        _host.Settings.Cloud = candidate;
        // Show the protected token in the textbox state (plain stays visible only while editing).
        _host.Settings.Save();
        _host.ApplyCloudSettingsChanged();
        _errorLabel.ForeColor = Theme.Green;
        _errorLabel.Text = candidate.Enabled ? "Saved – cloud settings applied." : "Saved – cloud mode is off.";
        _host.SetToast(_errorLabel.Text, ToastKind.Info, 3);
        RefreshStatus();
    }

    private async Task TestConnectionAsync()
    {
        if (_testing) return;
        _errorLabel.Text = string.Empty;
        var candidate = BuildCandidate(out var error);
        if (error != null) { _errorLabel.ForeColor = Theme.Red; _errorLabel.Text = error; return; }
        candidate.Normalize();
        candidate.Enabled = true;
        _testing = true;
        _testButton.Enabled = false;
        _connStatus.ForeColor = Theme.Amber;
        _connStatus.Text = "Testing connection …";
        try
        {
            var tmp = AppSettings.CreateDefault();
            tmp.Cloud = candidate;
            using var client = new CloudClient(tmp);
            var res = await client.TestConnectionAsync();
            _connStatus.ForeColor = res.Ok ? Theme.Green : Theme.Amber;
            _connStatus.Text = res.Message + (res.Ok && res.InstanceName != null ? $"\nInstance: {res.InstanceName} {res.Version}" : string.Empty);
        }
        catch (Exception ex)
        {
            _connStatus.ForeColor = Theme.Red;
            _connStatus.Text = "Connection test failed: " + ex.Message;
        }
        finally
        {
            _testing = false;
            _testButton.Enabled = true;
        }
    }

    private void UploadAll()
    {
        if (!_host.Settings.Cloud.IsConfigured)
        {
            _errorLabel.ForeColor = Theme.Amber;
            _errorLabel.Text = "Save cloud settings first (URL + token).";
            return;
        }
        int n = _host.UploadAllLocalClips();
        _errorLabel.ForeColor = n > 0 ? Theme.Green : Theme.TextMuted;
        _errorLabel.Text = n > 0 ? $"Queued {n} local clip(s) for upload." : "All local clips are already verified in the cloud.";
        _host.SetToast(_errorLabel.Text, ToastKind.Info, 3.5);
        RefreshStatus();
    }

    private async Task FreeUpAsync()
    {
        if (_busy) return;
        if (!_host.Settings.Cloud.IsConfigured)
        {
            _errorLabel.ForeColor = Theme.Amber;
            _errorLabel.Text = "Save cloud settings first (URL + token).";
            return;
        }
        var r = MessageBox.Show(this,
            "Free up local space?\n\nAll local clips that are verified in the cloud (matching SHA-256), not pinned and have no pending upload or rename are removed from this PC.\nThe cloud copies stay available; cloud-only clips can be saved back to this PC at any time.",
            "Free up local space", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (r != DialogResult.Yes) return;
        _busy = true;
        _freeUpButton.Enabled = false;
        _errorLabel.ForeColor = Theme.TextMuted;
        _errorLabel.Text = "Checking verified clips and freeing space …";
        try
        {
            var res = await _host.FreeUpLocalSpaceAsync();
            _errorLabel.ForeColor = res.EvictedCount > 0 ? Theme.Green : Theme.TextMuted;
            _errorLabel.Text = res.EvictedCount > 0
                ? $"{res.EvictedCount} clip(s) removed from this PC ({UiFormat.FileSize(res.BytesFreed)} freed). They remain in the cloud."
                : "No clip could be freed (none verified + unpinned, or cloud offline).";
            RefreshStatus();
        }
        catch (Exception ex)
        {
            _errorLabel.ForeColor = Theme.Red;
            _errorLabel.Text = "Free up failed: " + ex.Message;
        }
        finally
        {
            _busy = false;
            _freeUpButton.Enabled = true;
        }
    }

    private void ClearPlaybackCache()
    {
        long freed = CloudPlaybackCache.Clear(AppPaths.DataDir);
        _errorLabel.ForeColor = Theme.Green;
        _errorLabel.Text = $"Playback cache cleared ({UiFormat.FileSize(freed)} freed).";
        _host.SetToast(_errorLabel.Text, ToastKind.Info, 3);
        RefreshStatus();
    }

    private void RetryQueue()
    {
        _host.CloudQueue.RetryNow();
        if (_host.Settings.Cloud.IsConfigured) _host.CloudQueue.Start();
        _errorLabel.ForeColor = Theme.Green;
        _errorLabel.Text = "Retrying queued uploads and renames now.";
        RefreshStatus();
    }

    public void RefreshStatus()
    {
        if (IsDisposed || !IsHandleCreated || _statusLabel == null || _statusLabel.IsDisposed) return;
        try
        {
            var s = _host.Settings.Cloud;
            var lines = new List<string>();
            if (!s.Enabled) lines.Add("Cloud mode is off – the library shows local clips only.");
            else if (!s.IsConfigured) lines.Add("Cloud mode is not fully configured (URL + token required).");
            else if (_host.CloudIndex.Online)
            {
                lines.Add($"Connected: {_host.CloudIndex.InstanceName ?? "Cloud server"}");
                lines.Add($"Base URL: {_host.CloudIndex.BaseUrl ?? _host.CloudApi.CurrentBaseUrl}");
                lines.Add($"Cloud library: {_host.CloudIndex.Clips.Count} clip(s) · updated {(_host.CloudIndex.FetchedAtUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "never")}");
            }
            else
            {
                lines.Add("Cloud offline" + (string.IsNullOrWhiteSpace(_host.CloudIndex.LastError) ? string.Empty : " – " + _host.CloudIndex.LastError));
                lines.Add($"Cached cloud index: {_host.CloudIndex.Clips.Count} clip(s)");
            }
            var snap = _host.CloudQueue.Snapshot();
            if (snap.Uploads.Count == 0 && snap.PatchCount == 0) lines.Add("Upload queue: empty");
            else
            {
                string q = $"Upload queue: {snap.Uploads.Count} upload(s)";
                if (snap.PatchCount > 0) q += $" · {snap.PatchCount} rename(s) pending";
                lines.Add(q);
                foreach (var u in snap.Uploads.Take(3))
                {
                    if (u.State == "uploading") lines.Add($"  ↑ {u.FileName} – {u.Progress:0}%");
                    else if (u.State == "waiting") lines.Add($"  ! {u.FileName} – retry in {(u.NextAttemptUtc.HasValue ? Math.Max(0, (u.NextAttemptUtc.Value - DateTime.UtcNow).TotalSeconds) : 0):0}s" + (string.IsNullOrWhiteSpace(u.LastError) ? string.Empty : " (" + Shorten(u.LastError!, 44) + ")"));
                    else lines.Add($"  • {u.FileName} – queued");
                }
                if (snap.Uploads.Count > 3) lines.Add($"  … and {snap.Uploads.Count - 3} more");
            }
            var (cacheBytes, cacheFiles) = CloudPlaybackCache.GetStats(AppPaths.DataDir);
            int localCount = 0;
            try { localCount = _host.Library.GetAll().Count; } catch { /* ignore */ }
            lines.Add($"Local library: {localCount} clip(s) · playback cache: {UiFormat.FileSize(cacheBytes)} ({cacheFiles} file(s))");
            _statusLabel.Text = string.Join("\n", lines);
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Status unavailable: " + ex.Message;
        }
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }
}
