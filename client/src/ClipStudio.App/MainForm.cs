using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using ClipStudio.App.Controls;
using ClipStudio.Core;
using Microsoft.Win32;

namespace ClipStudio.App;

internal enum ToastKind
{
    Info,
    Warning,
    Error
}

internal sealed class MainForm : Form
{
    private const int HotkeyId = 0x4353;
    private const int WmHotkey = 0x0312;

    private static readonly CultureInfo German = CultureInfo.InvariantCulture;

    private readonly string[] _tabNames = ["Capture", "Library", "Import", "Settings"];
    private readonly FlatButton[] _navButtons = new FlatButton[4];
    private readonly StatusPill _statusPill = new();
    private readonly Panel _pageHost = new();

    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer _monitorTimer = new() { Interval = 1500 };
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer _cloudTimer = new() { Interval = 20000 };
    private bool _cloudRefreshing;
    private bool _cloudWasOffline;
    private DateTime _lastRetentionUtc = DateTime.MinValue;

    private Icon? _appIcon;
    private int _activeTab;
    private bool _formReady;
    private bool _pulsing;
    private float _pulsePhase;
    private bool _monitorBusy;
    private bool _discordSwitching;
    private bool _spotifySwitching;
    private bool _hotkeyRegistered;
    private uint _registeredMods;
    private uint _registeredKey;
    private bool _hotkeyInitialFailed;
    private bool _closingAfterStop;
    private bool _closeAfterStopRequested;

    private string? _toastText;
    private ToastKind _toastKind;
    private DateTime _toastUntilUtc;
    private bool _toastWasVisible;
    private string _freeSpaceText = string.Empty;
    private DateTime _lastFreeSpaceCheckUtc = DateTime.MinValue;
    private ClippedOverlayForm? _overlay;
    private bool _initialSyncStarted;

    internal AppSettings Settings { get; private set; }
    internal string FfmpegPath { get; private set; }
    internal string FfprobePath { get; private set; }
    internal AudioEngine Engine { get; } = new();
    internal LibraryService Library { get; private set; }
    internal List<MonitorInfo> Monitors { get; private set; }
    internal ClipSoundService ClipSound { get; } = new();
    internal CloudClient CloudApi { get; private set; } = null!;
    internal CloudLibraryState CloudIndex { get; private set; } = null!;
    internal CloudUploadQueue CloudQueue { get; private set; } = null!;

    internal CapturePage CapturePageControl { get; private set; } = null!;
    internal LibraryPage LibraryPageControl { get; private set; } = null!;
    internal ImportPage ImportPageControl { get; private set; } = null!;
    internal SettingsPage SettingsPageControl { get; private set; } = null!;

    internal string HotkeyDisplay => HotkeyHelper.Format(Settings.HotkeyModifiers, Settings.HotkeyKey);

    private readonly bool _probeNoActivate;

    public MainForm(AppSettings settings, bool probeNoActivate = false)
    {
        _probeNoActivate = probeNoActivate;
        Settings = settings;
        AppPaths.EnsureDirectories();
        FfmpegPath = FfmpegLocator.Find() ?? string.Empty;
        FfprobePath = FfmpegLocator.FindFfprobe() ?? string.Empty;
        Monitors = DxgiMonitorEnumerator.GetMonitors();
        Library = new LibraryService(AppPaths.DataDir, FfmpegPath, FfprobePath);
        CloudApi = new CloudClient(Settings);
        CloudIndex = new CloudLibraryState(AppPaths.DataDir);
        CloudIndex.LoadCache();
        CloudQueue = new CloudUploadQueue(() => Settings, CloudApi, AppPaths.DataDir);
        WireCloudQueue();

        Text = "ClipStudio – Continuous Recording, Clip Buffer & Library";
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        MinimumSize = new Size(Theme.S(this, 1080), Theme.S(this, 642));
        ClientSize = new Size(Theme.S(this, 1168), Theme.S(this, 628));
        try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { _appIcon = null; }
        if (_appIcon != null) Icon = _appIcon;

        _pageHost.BackColor = Theme.Bg;
        Controls.Add(_pageHost);

        for (int i = 0; i < _tabNames.Length; i++)
        {
            int idx = i;
            var b = new FlatButton
            {
                Text = _tabNames[i],
                Style = ButtonStyle.Ghost,
                Radius = 10,
                BackColor = Theme.Bg,
                Font = Theme.FontButton
            };
            b.Click += (_, _) => SelectTab(idx);
            _navButtons[i] = b;
            Controls.Add(b);
        }

        _statusPill.BackColor = Theme.Bg;
        Controls.Add(_statusPill);
        SetStatus("Ready", Theme.TextMuted, false);

        BuildPages(0);

        Engine.ClipFinalized += r => RunOnUi(() => _ = HandleClipFinalizedAsync(r));
        Engine.ClipFailed += (t, ex) => RunOnUi(() => HandleClipFailed(t, ex));
        Engine.Notice += n => RunOnUi(() => HandleEngineNotice(n));

        _uiTimer.Tick += OnUiTick;
        _monitorTimer.Tick += OnMonitorTick;
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Settings.Save(); };
        _cloudTimer.Tick += OnCloudTimerTick;
        _uiTimer.Start();
        _monitorTimer.Start();
    }

    private void WireCloudQueue()
    {
        CloudQueue.Changed += () => RunOnUi(OnCloudQueueChanged);
        CloudQueue.UploadCompleted += e => RunOnUi(() => _ = HandleCloudUploadCompletedAsync(e));
        CloudQueue.PatchCompleted += e => RunOnUi(() => _ = HandleCloudPatchCompletedAsync(e));
    }

    protected override bool ShowWithoutActivation => _probeNoActivate;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_probeNoActivate)
            {
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE (nur für den Offscreen-/Probe-Smoke-Test)
                cp.Style &= ~0x10000000;  // WS_VISIBLE nicht erzwingen
            }
            return cp;
        }
    }

    private void BuildPages(int selectTab)
    {
        _pageHost.SuspendLayout();
        foreach (Control c in _pageHost.Controls.Cast<Control>().ToList()) c.Dispose();
        _pageHost.Controls.Clear();

        CapturePageControl = new CapturePage(this);
        LibraryPageControl = new LibraryPage(this);
        ImportPageControl = new ImportPage(this);
        SettingsPageControl = new SettingsPage(this);
        foreach (var p in new Control[] { CapturePageControl, LibraryPageControl, ImportPageControl, SettingsPageControl })
        {
            p.Dock = DockStyle.Fill;
            p.Visible = false;
            _pageHost.Controls.Add(p);
        }
        _pageHost.ResumeLayout();
        SelectTab(Math.Clamp(selectTab, 0, 3), true);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(this);
        int targetW = Math.Min(Theme.S(this, 1184), wa.Width - Theme.S(this, 16));
        int targetH = Math.Min(Theme.S(this, 668), wa.Height - Theme.S(this, 12));
        Bounds = new Rectangle(wa.Left + (wa.Width - targetW) / 2, wa.Top + (wa.Height - targetH) / 2, targetW, targetH);
        _formReady = true;
        LayoutUi();
        CapturePageControl.UpdateDiscordInfo(ProcessDetector.FindDiscord());
        CapturePageControl.UpdateSpotifyInfo(ProcessDetector.FindSpotify());
        UpdateFreeSpace();
        if (_hotkeyInitialFailed)
        {
            SetToast($"Hotkey {HotkeyDisplay} is already in use – please change it in Settings.", ToastKind.Warning, 7);
        }
        StartInitialLibrarySync();
        StartCloudIfEnabled();
        ShowUpdateFailureIfAny();
        StartAutoUpdateCheck();
    }

    // ------------------------------------------------------------------ Update checker

    /// <summary>Running app version (normalized to 4 numeric components, revision ignored).</summary>
    internal static Version CurrentAppVersion => UpdateService.Normalize(Assembly.GetExecutingAssembly().GetName().Version);

    internal UpdateCheckResult? UpdateResult { get; private set; }
    internal bool UpdateDownloading { get; private set; }
    internal double UpdateDownloadProgress { get; private set; }
    internal string? UpdateInstallerPath { get; private set; }
    private bool _updateNotified, _updateInstalling;

    private void StartAutoUpdateCheck()
    {
        if (_probeNoActivate || Environment.GetEnvironmentVariable("CLIPSTUDIO_NO_UPDATE_CHECK") == "1") return;
        if (!Settings.AutoUpdateEnabled) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3500).ConfigureAwait(false);
                var res = await UpdateService.CheckAsync(CurrentAppVersion).ConfigureAwait(false);
                RunOnUi(() => ApplyUpdateResult(res, manual: false));
            }
            catch (Exception ex)
            {
                Log.Warn("Automatic update check failed", ex);
            }
        });
    }

    /// <summary>Starts the background download of a release installer (manual or automatic).</summary>
    internal void StartUpdateDownload(UpdateInfo info)
    {
        if (UpdateDownloading || _updateInstalling) return;
        if (UpdateService.IsInstallerDownloaded(info))
        {
            UpdateInstallerPath = UpdateService.GetInstallerPath(info);
            UpdateDownloading = false;
            SettingsPageControl?.RefreshUpdateUi();
            return;
        }
        UpdateDownloading = true;
        UpdateDownloadProgress = 0;
        UpdateInstallerPath = null;
        SettingsPageControl?.RefreshUpdateUi();
        _ = Task.Run(async () =>
        {
            try
            {
                var progress = new Progress<double>(p =>
                {
                    UpdateDownloadProgress = p;
                    RunOnUi(() => SettingsPageControl?.RefreshUpdateUi());
                });
                string path = await UpdateService.DownloadInstallerAsync(info, progress).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    UpdateDownloading = false;
                    UpdateDownloadProgress = 1;
                    UpdateInstallerPath = path;
                    SettingsPageControl?.RefreshUpdateUi();
                    SetToast($"Update v{info.LatestVersion.ToString(3)} downloaded – install it in Settings → About & license.", ToastKind.Info, 7);
                });
            }
            catch (Exception ex)
            {
                Log.Warn("Update download failed", ex);
                RunOnUi(() =>
                {
                    UpdateDownloading = false;
                    UpdateDownloadProgress = 0;
                    SettingsPageControl?.RefreshUpdateUi();
                    SetToast("Update download failed: " + ex.Message, ToastKind.Warning, 6);
                });
            }
        });
    }

    /// <summary>Runs the downloaded installer silently (UAC prompt) and restarts ClipStudio afterwards.</summary>
    internal void InstallDownloadedUpdate()
    {
        string? path = UpdateInstallerPath;
        if (_updateInstalling || string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        if (CapturePageControl != null && (CapturePageControl.IsCapturing || CapturePageControl.IsBusy))
        {
            SetToast("Please stop the recording before installing the update.", ToastKind.Warning, 4);
            return;
        }
        if (ImportPageControl != null && ImportPageControl.IsImporting)
        {
            SetToast("Please wait until the import has finished before installing the update.", ToastKind.Warning, 4);
            return;
        }
        _updateInstalling = true;
        try
        {
            var info = UpdateResult?.Update;
            string? verifyError = null;
            if (info == null || !UpdateService.VerifyDownloadedInstaller(info, out verifyError))
            {
                _updateInstalling = false;
                UpdateInstallerPath = null;
                SettingsPageControl?.RefreshUpdateUi();
                SetToast("Update installer verification failed: " + (verifyError ?? "no checksum available") + " Please download it again.", ToastKind.Warning, 7);
                return;
            }
            string? expectedSha = UpdateService.ReadExpectedSha(info);
            if (expectedSha == null)
            {
                _updateInstalling = false;
                SetToast("Update installer verification failed: missing checksum.", ToastKind.Warning, 6);
                return;
            }
            string exe = Environment.ProcessPath ?? string.Empty;
            string flag = Path.Combine(UpdateService.UpdatesDirectory, "install-failed.txt");
            static string Q(string s) => s.Replace("'", "''");
            // Verify the checksum again inside the elevated helper immediately before running the installer, so a
            // file swapped between download and install is rejected. If UAC is cancelled or the install fails, the
            // helper restarts the existing ClipStudio and records the reason for a toast on the next start.
            string script =
                "Start-Sleep -Milliseconds 1200; " +
                $"$inst = '{Q(path)}'; $exe = '{Q(exe)}'; $expected = '{Q(expectedSha)}'; $flag = '{Q(flag)}'; $ok = $false; $err = ''; " +
                "try { " +
                "$h = (Get-FileHash -LiteralPath $inst -Algorithm SHA256).Hash.ToLowerInvariant(); " +
                "if ($h -ne $expected) { throw 'checksum mismatch' }; " +
                "$p = Start-Process -FilePath $inst -ArgumentList '/VERYSILENT','/CLOSEAPPLICATIONS','/NORESTART','/SP-' -Verb RunAs -PassThru -Wait; " +
                "if ($p -and $p.ExitCode -eq 0) { $ok = $true } else { $err = 'installer exit code ' + $(if ($p) { $p.ExitCode } else { 'unknown' }) } " +
                "} catch { $err = $_.Exception.Message }; " +
                "if (-not $ok) { try { Set-Content -LiteralPath $flag -Value $err -Encoding UTF8 } catch {} }; " +
                $"if (Test-Path -LiteralPath $exe) {{ Start-Process -FilePath $exe }}";
            Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"" + script + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            Hide();
            Close();
        }
        catch (Exception ex)
        {
            _updateInstalling = false;
            SetToast("Update could not be started: " + ex.Message, ToastKind.Warning, 6);
        }
    }

    private void ShowUpdateFailureIfAny()
    {
        try
        {
            string flag = Path.Combine(UpdateService.UpdatesDirectory, "install-failed.txt");
            if (!File.Exists(flag)) return;
            string reason = File.ReadAllText(flag).Trim();
            File.Delete(flag);
            if (reason.Length > 0) SetToast("The update was not installed: " + reason, ToastKind.Warning, 8);
        }
        catch { /* ignore */ }
    }

    /// <summary>Manual "Check for updates" from Settings → About & license.</summary>
    internal async Task<UpdateCheckResult> RunUpdateCheckAsync()
    {
        UpdateCheckResult res;
        try { res = await UpdateService.CheckAsync(CurrentAppVersion); }
        catch (Exception ex)
        {
            Log.Warn("Update check failed", ex);
            res = new UpdateCheckResult { Ok = false, Error = "Could not reach GitHub." };
        }
        ApplyUpdateResult(res, manual: true);
        return res;
    }

    private void ApplyUpdateResult(UpdateCheckResult res, bool manual)
    {
        if (IsDisposed) return;
        UpdateResult = res;
        if (res.Ok && res.Update != null)
        {
            var info = res.Update;
            if (UpdateService.IsInstallerDownloaded(info))
            {
                UpdateInstallerPath = UpdateService.GetInstallerPath(info);
                UpdateDownloading = false;
            }
            if (Settings.AutoUpdateEnabled && !UpdateDownloading && UpdateInstallerPath == null) StartUpdateDownload(info);
        }
        else
        {
            UpdateInstallerPath = null;
            UpdateDownloading = false;
        }
        SettingsPageControl?.RefreshUpdateUi();
        if (res.Ok && res.Update != null)
        {
            if (manual || !_updateNotified)
            {
                var info = res.Update;
                string state = UpdateInstallerPath != null
                    ? "ready to install"
                    : UpdateDownloading ? "downloading in the background" : "open Settings → About & license to download";
                SetToast($"Update available: v{info.LatestVersion.ToString(3)} – {state}.", ToastKind.Info, 8);
                _updateNotified = true;
            }
        }
        else if (manual && res.Ok)
        {
            SetToast($"ClipStudio is up to date (v{CurrentAppVersion.ToString(3)}).", ToastKind.Info, 4);
        }
        else if (manual)
        {
            SetToast("Update check failed: " + (res.Error ?? "unknown error"), ToastKind.Warning, 5);
        }
    }

    private void StartInitialLibrarySync()
    {
        if (_initialSyncStarted) return;
        _initialSyncStarted = true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(FfprobePath) || !File.Exists(FfprobePath)) return;
                var res = await Library.SyncAsync().ConfigureAwait(false);
                RunOnUi(() =>
                {
                    LibraryPageControl?.ReloadFromLibrary();
                    SettingsPageControl?.UpdateStorageInfo();
                    if (res.Errors > 0) SetToast($"{res.Errors} MKV file(s) could not be read.", ToastKind.Warning, 6);
                });
            }
            catch (Exception ex)
            {
                Log.Error("Initial library sync failed", ex);
            }
        });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowTheme();
        InitialRegisterHotkey();
    }

    private void ApplyWindowTheme()
    {
        try
        {
            int dark = 1;
            _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            _ = DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
            int caption = ToColorRef(Theme.Bg);
            _ = DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
            int textColor = ToColorRef(Theme.Text);
            _ = DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int));
            int border = ToColorRef(Theme.Bg);
            _ = DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
        }
        catch { /* ältere Windows-Version */ }
    }

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private void InitialRegisterHotkey()
    {
        uint mods = Settings.HotkeyModifiers & 0xF;
        uint key = Settings.HotkeyKey;
        bool ok = RegisterHotKey(Handle, HotkeyId, mods | 0x4000, key);
        _hotkeyRegistered = ok;
        if (ok)
        {
            _registeredMods = mods;
            _registeredKey = key;
        }
        else
        {
            _hotkeyInitialFailed = true;
            Log.Warn($"Hotkey {HotkeyHelper.Format(mods, key)} could not be registered.");
        }
    }

    /// <summary>Setzt einen neuen globalen Hotkey; bei Konflikt bleibt der alte erhalten.</summary>
    internal bool TryUpdateHotkey(uint modifiers, uint key, bool showToast = true)
    {
        modifiers &= 0xF;
        if (!IsHandleCreated)
        {
            Settings.HotkeyModifiers = modifiers;
            Settings.HotkeyKey = key;
            MarkSettingsDirty();
            return true;
        }
        uint oldMods = _registeredMods, oldKey = _registeredKey;
        bool hadOld = _hotkeyRegistered;
        if (hadOld) UnregisterHotKey(Handle, HotkeyId);

        bool ok = RegisterHotKey(Handle, HotkeyId, modifiers | 0x4000, key);
        if (!ok)
        {
            if (hadOld && RegisterHotKey(Handle, HotkeyId, oldMods | 0x4000, oldKey))
            {
                _hotkeyRegistered = true;
                _registeredMods = oldMods;
                _registeredKey = oldKey;
                Settings.HotkeyModifiers = oldMods;
                Settings.HotkeyKey = oldKey;
            }
            else
            {
                _hotkeyRegistered = false;
            }
            if (showToast) SetToast($"Hotkey {HotkeyHelper.Format(modifiers, key)} is already in use – please choose another one.", ToastKind.Warning, 5);
            return false;
        }

        _hotkeyRegistered = true;
        _registeredMods = modifiers;
        _registeredKey = key;
        Settings.HotkeyModifiers = modifiers;
        Settings.HotkeyKey = key;
        MarkSettingsDirty();
        CapturePageControl?.UpdateHotkeyBadge();
        if (showToast) SetToast("Hotkey set: " + HotkeyHelper.Format(modifiers, key), ToastKind.Info, 3);
        return true;
    }

    private void UnregisterHotkey()
    {
        if (!_hotkeyRegistered) return;
        try { UnregisterHotKey(Handle, HotkeyId); } catch { /* egal */ }
        _hotkeyRegistered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam.ToInt64() == HotkeyId)
        {
            CapturePageControl?.TriggerClip();
            return;
        }
        base.WndProc(ref m);
    }

    internal void OnClipTriggered()
    {
        try
        {
            if (Settings.ClipSoundEnabled && Settings.ClipSoundVolume > 0)
            {
                double dur = ClipSound.GetDurationSeconds(Settings);
                Engine.SuppressPcCapture(Math.Min(3.0, dur + 0.25));
                ClipSound.Play(Settings);
            }
            if (Settings.OverlayEnabled) ShowOverlay();
        }
        catch (Exception ex)
        {
            Log.Warn("Clip feedback failed", ex);
        }
        long lenFrames = (long)Settings.ClipLengthSeconds * AudioConst.SampleRate;
        SetToast($"Saving the last {CaptureCard.FormatMinSec(lenFrames)} min – clip is being created in the background …", ToastKind.Info, 3.5);
    }

    internal void ShowOverlay()
    {
        try
        {
            _overlay?.Close();
            var ov = new ClippedOverlayForm(Settings.OverlayText, 1500);
            _overlay = ov;
            ov.FormClosed += (_, _) => { if (ReferenceEquals(_overlay, ov)) _overlay = null; };
            ov.Show();
        }
        catch (Exception ex)
        {
            Log.Warn("Overlay could not be shown", ex);
        }
    }

    private async Task HandleClipFinalizedAsync(ClipResult result)
    {
        try
        {
            var clip = await Library.ProbeFileAsync(result.MkvPath);
            LibraryPageControl?.ReloadFromLibrary();
            SettingsPageControl?.UpdateStorageInfo();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
            if (result.Warning != null)
                SetToast("Clip saved, but: " + result.Warning, ToastKind.Warning, 9);
            else
                SetToast($"Clip saved: {result.Title} · {UiFormat.DurationShort(result.DurationSeconds)} · {UiFormat.FileSize(result.SizeBytes)}", ToastKind.Info, 5);
            if (clip == null) Log.Warn("Saved clip could not be added to the library: " + result.MkvPath);
            else OnClipCreated(clip);
        }
        catch (Exception ex)
        {
            Log.Error("Error updating the library after saving a clip", ex);
            SetToast("Clip saved, but the library could not be updated: " + ex.Message, ToastKind.Warning, 6);
        }
    }

    private void HandleClipFailed(string title, Exception ex)
    {
        Log.Error("Clip finalization failed: " + title, ex);
        SetToast($"{title} could not be saved: {ex.Message}", ToastKind.Error, 10);
    }

    private void HandleEngineNotice(EngineNotice notice)
    {
        if (notice.Level == EngineNoticeLevel.Warning)
        {
            Log.Warn("Notice: " + notice.Message, notice.Exception);
            SetToast(notice.Message, ToastKind.Warning, 8);
        }
        else if (notice.Level == EngineNoticeLevel.Error)
        {
            Log.Error("Error: " + notice.Message, notice.Exception);
            SetToast(notice.Message, ToastKind.Error, 9);
        }
        else
        {
            SetToast(notice.Message, ToastKind.Info, 5);
        }
    }

    internal void ShowStartError(string title, Exception ex)
    {
        Log.Error(title, ex);
        string detail = ex.Message;
        SetToast(title + ": " + detail, ToastKind.Error, 8);
        MessageBox.Show(this, title + ".\n\n" + detail + "\n\nSee the log for details:\n" + Log.LogFilePath, "ClipStudio",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    internal void MarkSettingsDirty()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    internal void SetStatus(string text, Color dotColor, bool pulsing)
    {
        _pulsing = pulsing;
        _statusPill.SetState(text, dotColor, pulsing);
        if (_formReady)
        {
            _statusPill.Location = new Point(ClientSize.Width - Theme.S(this, 16) - _statusPill.Width, Theme.S(this, 21));
        }
    }

    internal void SetToast(string text, ToastKind kind, double seconds)
    {
        _toastText = text;
        _toastKind = kind;
        _toastUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
        _toastWasVisible = true;
        InvalidateFooter();
    }

    internal void OnCaptureStateChanged(bool capturing)
    {
        InvalidateFooter();
    }

    private void InvalidateFooter()
    {
        if (!IsDisposed && IsHandleCreated) Invalidate(new Rectangle(0, Math.Max(0, ClientSize.Height - Theme.S(this, 30)), ClientSize.Width, Theme.S(this, 30)), false);
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        if (_pulsing)
        {
            _pulsePhase = (_pulsePhase + 0.035f) % 1f;
            _statusPill.SetPulse(_pulsePhase);
        }
        bool toastVisible = _toastText != null && now < _toastUntilUtc;
        if (_toastWasVisible && !toastVisible)
        {
            _toastWasVisible = false;
            InvalidateFooter();
        }
        if ((now - _lastFreeSpaceCheckUtc).TotalSeconds > 5)
        {
            UpdateFreeSpace();
        }
    }

    private async void OnMonitorTick(object? sender, EventArgs e)
    {
        if (!_formReady || _monitorBusy || IsDisposed) return;
        _monitorBusy = true;
        try
        {
            var info = ProcessDetector.FindDiscord();
            var spotify = ProcessDetector.FindSpotify();
            if (IsDisposed || !IsHandleCreated) return;
            if (!_discordSwitching) CapturePageControl?.UpdateDiscordInfo(info, false);
            if (!_spotifySwitching) CapturePageControl?.UpdateSpotifyInfo(spotify, false);

            bool capturing = CapturePageControl != null && CapturePageControl.IsCapturing;
            if (capturing && !_discordSwitching)
            {
                int? currentPid = Engine.DiscordPid;
                if ((info?.Pid) != currentPid)
                {
                    _discordSwitching = true;
                    CapturePageControl?.UpdateDiscordInfo(info, true);
                    try
                    {
                        bool ok = await Engine.SwitchDiscordTargetAsync(info);
                        if (ok && !IsDisposed)
                        {
                            SetToast(info != null
                                ? $"Discord connected ({info.DisplayName}.exe, PID {info.Pid})."
                                : "Discord closed – PC Audio is captured without Discord.", ToastKind.Info, 4);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Switching the Discord source failed", ex);
                        SetToast("Discord source could not be updated.", ToastKind.Warning, 5);
                    }
                    finally { _discordSwitching = false; }
                    if (!IsDisposed) CapturePageControl?.UpdateDiscordInfo(ProcessDetector.FindDiscord(), false);
                }
            }
            if (capturing && !_spotifySwitching)
            {
                int? currentPid = Engine.SpotifyPid;
                if ((spotify?.Pid) != currentPid)
                {
                    _spotifySwitching = true;
                    CapturePageControl?.UpdateSpotifyInfo(spotify, true);
                    try
                    {
                        bool ok = await Engine.SwitchSpotifyTargetAsync(spotify);
                        if (ok && !IsDisposed)
                        {
                            SetToast(spotify != null
                                ? $"Spotify connected ({spotify.DisplayName}.exe, PID {spotify.Pid})."
                                : "Spotify closed – the Spotify track stays silent.", ToastKind.Info, 4);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Switching the Spotify source failed", ex);
                        SetToast("Spotify source could not be updated.", ToastKind.Warning, 5);
                    }
                    finally { _spotifySwitching = false; }
                    if (!IsDisposed) CapturePageControl?.UpdateSpotifyInfo(ProcessDetector.FindSpotify(), false);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Process monitoring failed", ex);
        }
        finally
        {
            _monitorBusy = false;
        }
    }

    internal void UpdateFreeSpace()
    {
        _lastFreeSpaceCheckUtc = DateTime.UtcNow;
        string text = string.Empty;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(AppPaths.DataDir));
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    double gb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                    text = gb >= 10 ? Math.Round(gb).ToString("0", CultureInfo.InvariantCulture) + " GB free" : gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB free";
                }
            }
        }
        catch { text = string.Empty; }
        if (text != _freeSpaceText)
        {
            _freeSpaceText = text;
            InvalidateFooter();
        }
    }

    internal void SelectTab(int index, bool force = false)
    {
        if (index < 0 || index >= _tabNames.Length) return;
        if (!force && index == _activeTab)
        {
            ActivatePage(index);
            return;
        }
        _activeTab = index;
        if (CapturePageControl != null)
        {
            CapturePageControl.Visible = index == 0;
            LibraryPageControl.Visible = index == 1;
            ImportPageControl.Visible = index == 2;
            SettingsPageControl.Visible = index == 3;
        }
        for (int i = 0; i < _navButtons.Length; i++)
        {
            bool active = i == index;
            _navButtons[i].Style = active ? ButtonStyle.Primary : ButtonStyle.Ghost;
            _navButtons[i].AccentOverride = active ? Theme.Accent : null;
            _navButtons[i].Invalidate();
        }
        ActivatePage(index);
    }

    private void ActivatePage(int index)
    {
        if (!_formReady) return;
        switch (index)
        {
            case 1: LibraryPageControl?.OnActivated(); break;
            case 2: ImportPageControl?.OnActivated(); break;
            case 3: SettingsPageControl?.RefreshFromSettings(); break;
        }
    }

    internal void OpenSetupAssistant(int initialStep = 0)
    {
        if (CapturePageControl != null && (CapturePageControl.IsCapturing || CapturePageControl.IsBusy))
        {
            SetToast("Please stop the recording before changing the setup.", ToastKind.Warning, 4);
            return;
        }
        using var dlg = new SetupAssistantForm(AppPaths.DataDir, Settings.Clone(), Monitors, isFirstRun: false, initialStep);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            AppPaths.SetDataDir(dlg.SelectedDataDir);
            var ns = dlg.ResultSettings;
            ns.SetupCompleted = true;
            ns.Normalize();
            Settings = ns;
            Settings.Save();
            Library = new LibraryService(AppPaths.DataDir, FfmpegPath, FfprobePath);
            Monitors = DxgiMonitorEnumerator.GetMonitors();
            ApplyAutostart(Settings.AutostartWithWindows);
            TryUpdateHotkey(Settings.HotkeyModifiers, Settings.HotkeyKey, showToast: false);
            BuildPages(0);
            _initialSyncStarted = false;
            StartInitialLibrarySync();
            ReinitCloudForDataDir();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
            SetToast("Setup applied – data folder: " + AppPaths.DataDir, ToastKind.Info, 5);
        }
        catch (Exception ex)
        {
            ShowStartError("Setup could not be applied", ex);
        }
    }

    /// <summary>Übernimmt einen neuen Datenordner (nach Move/Wechsel in den Einstellungen): Zeiger, Library, Seiten.</summary>
    internal void ApplyDataDirChange(string newDir)
    {
        try
        {
            AppPaths.SetDataDir(newDir);
            Library = new LibraryService(AppPaths.DataDir, FfmpegPath, FfprobePath);
            ReinitCloudForDataDir();
            LibraryPageControl?.ReloadFromLibrary();
            LibraryPageControl?.TriggerSync();
            SettingsPageControl?.RefreshFromSettings();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
            SetToast("Data folder: " + AppPaths.DataDir, ToastKind.Info, 4);
        }
        catch (Exception ex)
        {
            ShowStartError("Data folder could not be changed", ex);
        }
    }

    // ------------------------------------------------------------------ ClipStudio Cloud

    private void StartCloudIfEnabled()
    {
        if (!Settings.Cloud.IsConfigured)
        {
            UpdateFooterCloud();
            return;
        }
        CloudQueue.Start();
        if (!_cloudTimer.Enabled) _cloudTimer.Start();
        _ = RefreshCloudAsync(false);
        _ = RunRetentionAsync(false);
    }

    private async void OnCloudTimerTick(object? sender, EventArgs e)
    {
        if (!Settings.Cloud.IsConfigured) return;
        await RefreshCloudAsync(false);
        if ((DateTime.UtcNow - _lastRetentionUtc).TotalMinutes >= 15)
            await RunRetentionAsync(false);
    }

    internal async Task RefreshCloudAsync(bool manual)
    {
        if (!Settings.Cloud.IsConfigured)
        {
            CloudIndex.MarkOffline("Cloud is not configured.");
            ReloadMergedUi();
            return;
        }
        if (_cloudRefreshing) return;
        _cloudRefreshing = true;
        bool ok = false;
        string? err = null;
        try
        {
            ok = await CloudIndex.RefreshAsync(CloudApi);
            err = CloudIndex.LastError;
        }
        catch (Exception ex)
        {
            err = ex.Message;
            CloudIndex.MarkOffline(err);
        }
        finally
        {
            _cloudRefreshing = false;
        }
        RunOnUi(() =>
        {
            if (IsDisposed) return;
            ReloadMergedUi();
            UpdateFooterCloud();
            SettingsPageControl?.RefreshCloudStatus();
                if (manual || (ok && _cloudWasOffline))
                SetToast(ok ? $"Cloud library updated ({CloudIndex.Clips.Count} clip(s))." : "Cloud refresh failed: " + err, ok ? ToastKind.Info : ToastKind.Warning, 4);
            else if (!ok && !_cloudWasOffline)
                SetToast("Cloud not reachable – showing local + cached clips.", ToastKind.Warning, 5);
            _cloudWasOffline = !ok;
        });
    }

    internal void ReloadMergedUi()
    {
        LibraryPageControl?.ReloadFromLibrary();
        UpdateFooterCloud();
    }

    internal List<LibraryClip> GetMergedLibraryClips()
    {
        var local = Library.GetAll();
        if (!Settings.Cloud.Enabled) return local;
        return CloudIndex.Merge(local,
            id =>
            {
                var st = CloudQueue.GetStatus(id);
                return (st.Pending, st.State, st.Error);
            },
            id => CloudQueue.HasPendingPatch(id));
    }

    private void OnCloudQueueChanged()
    {
        LibraryPageControl?.RefreshCloudBadges();
        UpdateFooterCloud();
        SettingsPageControl?.RefreshCloudStatus();
    }

    private async Task HandleCloudUploadCompletedAsync(CloudUploadCompleted e)
    {
        try
        {
            Library.MarkUploaded(e.ClipId, e.Sha256);
            await RefreshCloudAsync(false);
            ReloadMergedUi();
            SettingsPageControl?.UpdateStorageInfo();
            var result = await RunRetentionAsync(false);
            if (result.EvictedCount == 0)
            {
                string title = string.IsNullOrWhiteSpace(e.CloudClip.DisplayTitle) ? e.CloudClip.Title : e.CloudClip.DisplayTitle;
                SetToast("Uploaded to cloud: " + title, ToastKind.Info, 4);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Post-upload handling failed", ex);
        }
    }

    private async Task HandleCloudPatchCompletedAsync(CloudPatchCompleted e)
    {
        await RefreshCloudAsync(false);
        ReloadMergedUi();
    }

    private async Task<RetentionResult> RunRetentionAsync(bool freeUpAll)
    {
        _lastRetentionUtc = DateTime.UtcNow;
        if (!Settings.Cloud.Enabled || !CloudIndex.Online) return new RetentionResult();
        RetentionResult result;
        try
        {
            result = await RetentionService.ApplyAsync(Settings, Library, CloudIndex, CloudQueue, freeUpAll);
        }
        catch (Exception ex)
        {
            Log.Warn("Retention policy failed", ex);
            return new RetentionResult();
        }
        if (result.EvictedCount > 0)
        {
            RunOnUi(() =>
            {
                ReloadMergedUi();
                SettingsPageControl?.UpdateStorageInfo();
                _lastFreeSpaceCheckUtc = DateTime.MinValue;
                UpdateFreeSpace();
                        SetToast(result.ToString(), ToastKind.Info, 5);
            });
        }
        return result;
    }

    /// <summary>Evicts every verified, non-pinned local clip that has no pending upload/rename ("Free up local space…").</summary>
    internal async Task<RetentionResult> FreeUpLocalSpaceAsync()
    {
        if (!Settings.Cloud.IsConfigured) return new RetentionResult();
        if (!CloudIndex.Online) await RefreshCloudAsync(false);
        return await RunRetentionAsync(true);
    }

    /// <summary>Called after a clip was saved or imported: auto-uploads it when cloud mode is active.</summary>
    internal void OnClipCreated(LibraryClip? clip)
    {
        if (clip == null) return;
        if (!Settings.Cloud.Enabled || !Settings.Cloud.IsConfigured || !Settings.Cloud.UploadAuto) return;
        if (string.IsNullOrEmpty(clip.FilePath) || !File.Exists(clip.FilePath)) return;
        CloudQueue.Enqueue(clip.FilePath, clip.Id);
        CloudQueue.Start();
    }

    /// <summary>Called after a local clip was trimmed and its original file was overwritten: re-uploads the cloud copy if one exists.</summary>
    internal void OnTrimmedClip(LibraryClip original, LibraryClip updated)
    {
        if (original == null || updated == null) return;
        if (!Settings.Cloud.Enabled || !Settings.Cloud.IsConfigured) return;
        if (!original.IsCloud || original.CloudTombstone) return;
        if (string.IsNullOrEmpty(updated.FilePath) || !File.Exists(updated.FilePath)) return;
        CloudQueue.Enqueue(updated.FilePath, updated.Id);
        CloudQueue.Start();
    }

    /// <summary>Applies changed cloud settings (from the cloud dialog): restarts queue/refresh as needed.</summary>
    internal void ApplyCloudSettingsChanged()
    {
        CloudApi.UpdateSettings(Settings);
        if (Settings.Cloud.IsConfigured)
        {
            CloudQueue.Start();
            if (!_cloudTimer.Enabled) _cloudTimer.Start();
            _ = RefreshCloudAsync(true);
            _ = RunRetentionAsync(false);
        }
        else
        {
            if (!Settings.Cloud.Enabled) CloudIndex.MarkOffline("Cloud disabled.");
            ReloadMergedUi();
            UpdateFooterCloud();
            SettingsPageControl?.RefreshCloudStatus();
            }
    }

    /// <summary>Recreates cloud state/queue after the data folder changed (queue/cache files live in the data folder).</summary>
    private void ReinitCloudForDataDir()
    {
        _cloudTimer.Stop();
        try { CloudQueue.Stop(); CloudQueue.Dispose(); } catch { /* ignore */ }
        _cloudRefreshing = false;
        _cloudWasOffline = false;
        _lastRetentionUtc = DateTime.MinValue;
        CloudApi.UpdateSettings(Settings);
        CloudIndex = new CloudLibraryState(AppPaths.DataDir);
        CloudIndex.LoadCache();
        CloudQueue = new CloudUploadQueue(() => Settings, CloudApi, AppPaths.DataDir);
        WireCloudQueue();
        ReloadMergedUi();
        SettingsPageControl?.RefreshCloudStatus();
        if (_formReady) StartCloudIfEnabled();
    }

    /// <summary>Renames a clip: local replica via MKV retag, cloud copy via PATCH (queued offline; cloud-only clips are renamed via PATCH only).</summary>
    internal async Task<LibraryClip?> RenameClipAsync(LibraryClip clip, string newTitle)
    {
        newTitle = (newTitle ?? string.Empty).Trim();
        if (newTitle.Length == 0) return null;
        if (clip.IsLocal && File.Exists(clip.FilePath))
        {
            var updated = await Task.Run(() => Library.RetagAndRenameAsync(clip, newTitle));
            if (Settings.Cloud.Enabled && clip.IsCloud) EnqueueCloudRename(clip, newTitle);
            return updated;
        }
        if (clip.IsCloud)
        {
            clip.Title = newTitle;
            clip.PendingState = "Renaming queued";
            EnqueueCloudRename(clip, newTitle);
            return clip;
        }
        return null;
    }

    private void EnqueueCloudRename(LibraryClip clip, string newTitle)
    {
        if (!Settings.Cloud.Enabled || !clip.IsCloud) return;
        CloudQueue.EnqueuePatch(clip.Id, newTitle);
        CloudQueue.Start();
    }

    /// <summary>Downloads a cloud-only clip to this PC (verified stream) and stores it in the local library.</summary>
    internal async Task<bool> DownloadCloudClipAsync(LibraryClip clip)
    {
        if (!clip.IsCloud || !Settings.Cloud.Enabled || !Settings.Cloud.IsConfigured)
        {
            SetToast("Cloud clip is not available.", ToastKind.Warning, 4);
            return false;
        }
        string tmp = Path.Combine(AppPaths.WorkRoot, "cloud-" + CloudPaths.SanitizeId(clip.Id) + ".download.mkv");
        try
        {
            Directory.CreateDirectory(AppPaths.WorkRoot);
            SetToast($"Saving “{ClipTitles.DisplayTitle(clip)}” to this PC …", ToastKind.Info, 3.5);
            await CloudApi.DownloadClipAsync(clip.Id, tmp, expectedSha256: clip.CloudSha256, expectedSize: clip.SizeBytes);
            string fileName = ClipNaming.BuildFileName(clip.RecordedAtLocal, clip.Title, clip.Id);
            string target = ClipNaming.GetUniqueFilePath(Library.ClipsDir, fileName);
            File.Move(tmp, target, overwrite: true);
            var probed = await Library.ProbeFileAsync(target);
            if (probed == null) throw new InvalidOperationException("The downloaded clip could not be read.");
            if (!string.IsNullOrWhiteSpace(clip.CloudSha256)) Library.MarkUploaded(probed.Id, clip.CloudSha256);
            ReloadMergedUi();
            SettingsPageControl?.UpdateStorageInfo();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
            SetToast("Saved to this PC: " + ClipTitles.DisplayTitle(probed), ToastKind.Info, 4);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Cloud clip could not be saved locally", ex);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            SetToast("Saving to this PC failed: " + ex.Message, ToastKind.Error, 6);
            return false;
        }
    }

    /// <summary>Queues all local clips that are not yet verified in the cloud (including clips removed from the cloud earlier).</summary>
    internal int UploadAllLocalClips()
    {
        if (!Settings.Cloud.IsConfigured) return 0;
        int count = 0;
        foreach (var c in GetMergedLibraryClips())
        {
            if (!c.IsLocal || c.IsCloudOnly) continue;
            if (string.IsNullOrEmpty(c.FilePath) || !File.Exists(c.FilePath)) continue;
            bool verified = c.IsCloud && !string.IsNullOrEmpty(c.Sha256) && string.Equals(c.Sha256, c.CloudSha256, StringComparison.OrdinalIgnoreCase);
            if (verified) continue;
            CloudQueue.Enqueue(c.FilePath, c.Id);
            count++;
        }
        if (count > 0) CloudQueue.Start();
        return count;
    }

    internal async Task<bool> DeleteFromCloudAsync(string clipId)
    {
        if (!Settings.Cloud.IsConfigured)
        {
            SetToast("Cloud is not configured.", ToastKind.Warning, 4);
            return false;
        }
        try
        {
            CloudQueue.RemoveUpload(clipId);
            CloudQueue.RemovePatch(clipId);
            await CloudApi.DeleteClipAsync(clipId);
            CloudPlaybackCache.Remove(AppPaths.DataDir, clipId);
            await RefreshCloudAsync(false);
            ReloadMergedUi();
            SettingsPageControl?.UpdateStorageInfo();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Delete from cloud failed", ex);
            SetToast("Delete from cloud failed: " + ex.Message, ToastKind.Error, 6);
            return false;
        }
    }

    internal async Task<bool> DeleteEverywhereAsync(LibraryClip clip)
    {
        if (clip.IsCloud || (Settings.Cloud.IsConfigured && clip.IsCloudOnly))
        {
            if (!await DeleteFromCloudAsync(clip.Id)) return false;
        }
        if (clip.IsLocal)
        {
            Library.DeleteLocalClip(clip.Id, toRecycleBin: true);
            ReloadMergedUi();
            SettingsPageControl?.UpdateStorageInfo();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
        }
        return true;
    }

    internal void RemoveFromThisPc(LibraryClip clip)
    {
        if (!clip.IsLocal) return;
        if (Library.DeleteLocalClip(clip.Id, toRecycleBin: true))
        {
            ReloadMergedUi();
            SettingsPageControl?.UpdateStorageInfo();
            _lastFreeSpaceCheckUtc = DateTime.MinValue;
            UpdateFreeSpace();
            SetToast("Clip moved to the Recycle Bin.", ToastKind.Info, 3);
        }
        else
        {
            SetToast("Clip could not be moved to the Recycle Bin.", ToastKind.Error, 5);
        }
    }

    private string BuildCloudFooterText()
    {
        if (!Settings.Cloud.Enabled) return string.Empty;
        var snap = CloudQueue.Snapshot();
        int queued = snap.Uploads.Count + snap.PatchCount;
        if (!Settings.Cloud.IsConfigured) return "Cloud: not configured";
        if (!CloudIndex.Online) return "Cloud offline" + (queued > 0 ? $" · {queued} queued" : string.Empty);
        var active = snap.Uploads.FirstOrDefault(u => u.State == "uploading");
        if (active != null) return $"Cloud: uploading {active.Progress:0}%";
        if (snap.Uploads.Count > 0) return $"Cloud: {snap.Uploads.Count} upload{(snap.Uploads.Count == 1 ? "" : "s")} queued";
        if (snap.PatchCount > 0) return $"Cloud: {snap.PatchCount} rename queued";
        return $"Cloud: synced ({CloudIndex.Clips.Count} clip{(CloudIndex.Clips.Count == 1 ? "" : "s")})";
    }

    private void UpdateFooterCloud()
    {
        if (IsDisposed) return;
        InvalidateFooter();
    }

    internal static void ApplyAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            if (enable) key.SetValue("ClipStudio", $"\"{Application.ExecutablePath}\"");
            else key.DeleteValue("ClipStudio", throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Warn("Autostart could not be set", ex);
        }
    }

    private void LayoutUi()
    {
        if (ClientSize.Width < 100 || ClientSize.Height < 100) return;
        int pad = Theme.S(this, 16);
        int headerH = Theme.S(this, 56);
        int footerH = Theme.S(this, 24);
        _pageHost.Bounds = new Rectangle(0, headerH, ClientSize.Width, Math.Max(100, ClientSize.Height - headerH - footerH));

        int navW = Theme.S(this, 108), navH = Theme.S(this, 32), navGap = Theme.S(this, 4);
        int navX = pad + Theme.S(this, 330);
        for (int i = 0; i < _navButtons.Length; i++)
            _navButtons[i].Bounds = new Rectangle(navX + i * (navW + navGap), Theme.S(this, 14), navW, navH);

        _statusPill.Location = new Point(ClientSize.Width - pad - _statusPill.Width, Theme.S(this, 21));
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_formReady)
        {
            LayoutUi();
            InvalidateFooter();
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Bg);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Theme.S(this, 16);
        Theme.DrawLogo(g, new RectangleF(pad, Theme.S(this, 12), Theme.S(this, 34), Theme.S(this, 34)));
        TextRenderer.DrawText(g, "ClipStudio", Theme.FontBig, new Rectangle(pad + Theme.S(this, 46), Theme.S(this, 8), Theme.S(this, 270), Theme.S(this, 25)), Theme.Text, Theme.LeftCenter);
        TextRenderer.DrawText(g, "Continuous Recording, Clip Buffer & MKV Library", Theme.FontSmall, new Rectangle(pad + Theme.S(this, 46), Theme.S(this, 31), Theme.S(this, 300), Theme.S(this, 17)), Theme.TextMuted, Theme.LeftCenter);
        using (var pen = new Pen(Theme.BorderSoft, 1f))
        {
            g.DrawLine(pen, pad, Theme.S(this, 54), ClientSize.Width - pad, Theme.S(this, 54));
        }
        DrawFooter(g);
    }

    private void DrawFooter(Graphics g)
    {
        int pad = Theme.S(this, 16);
        var now = DateTime.UtcNow;
        bool toast = _toastText != null && now < _toastUntilUtc;

        string message;
        Color dotColor;
        if (toast)
        {
            message = _toastText!;
            dotColor = _toastKind switch { ToastKind.Error => Theme.Red, ToastKind.Warning => Theme.Amber, _ => Theme.Accent };
        }
        else if (CapturePageControl != null && CapturePageControl.IsCapturing)
        {
            long len = (long)Settings.ClipLengthSeconds * AudioConst.SampleRate;
            message = "Recording running – " + HotkeyDisplay + " saves the last " + CaptureCard.FormatMinSec(len) + " min in the Clip Buffer.";
            dotColor = Theme.Accent;
        }
        else
        {
            message = "Ready (default: Off) – select Clip Buffer or Continuous Recording, then start.";
            dotColor = Theme.TextDim;
        }

        bool ffmpegOk = !string.IsNullOrEmpty(FfmpegPath) && File.Exists(FfmpegPath);
        string cloudText = BuildCloudFooterText();
        string right = (cloudText.Length > 0 ? cloudText + "  ·  " : string.Empty)
            + (ffmpegOk ? "FFmpeg ready" : "FFmpeg missing") + (_freeSpaceText.Length > 0 ? "  ·  " + _freeSpaceText : "");
        Color rightColor = ffmpegOk ? Theme.TextDim : Theme.Amber;
        int footerHeight = Theme.S(this, 24);
        int footerY = ClientSize.Height - footerHeight;
        var rightSize = TextRenderer.MeasureText(right, Theme.FontSmall, new Size(4000, 100), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        var rightRect = new Rectangle(ClientSize.Width - pad - rightSize.Width - Theme.S(this, 4), footerY, rightSize.Width + Theme.S(this, 4), footerHeight);
        TextRenderer.DrawText(g, right, Theme.FontSmall, rightRect, rightColor, Theme.RightCenter);

        float dotSize = Theme.F(this, 5f);
        float dotX = pad + Theme.S(this, 2);
        float dotY = footerY + footerHeight / 2f - dotSize / 2f;
        using (var db = new SolidBrush(dotColor)) g.FillEllipse(db, dotX, dotY, dotSize, dotSize);
        int textLeft = pad + Theme.S(this, 14);
        int textRight = rightRect.Left - Theme.S(this, 16);
        var msgRect = new Rectangle(textLeft, footerY, Math.Max(10, textRight - textLeft), footerHeight);
        TextRenderer.DrawText(g, message, Theme.FontSmall, msgRect, toast ? Theme.Text : Theme.TextMuted, Theme.LeftCenter);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        bool active = CapturePageControl != null && (CapturePageControl.IsCapturing || CapturePageControl.IsBusy);
        if (!_closingAfterStop && active)
        {
            e.Cancel = true;
            if (CapturePageControl!.IsBusy)
            {
                SetToast("Please wait until the current operation has finished.", ToastKind.Info, 3);
                return;
            }
            var result = MessageBox.Show(this,
                "Recording is still running.\n\nStop the recording, save the clip and close ClipStudio?\nBuffered minutes that have not been saved yet will be lost.",
                "ClipStudio", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (result == DialogResult.Yes)
            {
                _closingAfterStop = true;
                _ = CloseAfterStopAsync();
            }
            return;
        }
        if (!e.Cancel)
        {
            // Laufende Importe sauber abbrechen (FFmpeg beenden, Temp-Datei aufräumen), bevor die App schließt.
            ImportPageControl?.CancelForClose();
        }
        base.OnFormClosing(e);
        if (!e.Cancel) CleanupOnClose();
    }

    private async Task CloseAfterStopAsync()
    {
        try { if (CapturePageControl != null) await CapturePageControl.StopForCloseAsync(); }
        catch (Exception ex) { Log.Error("Error while stopping before closing", ex); }
        _closingAfterStop = true;
        Close();
    }

    private void CleanupOnClose()
    {
        _uiTimer.Stop();
        _monitorTimer.Stop();
        _saveTimer.Stop();
        _cloudTimer.Stop();
        _closeAfterStopRequested = true;
        try { CloudQueue?.Dispose(); } catch (Exception ex) { Log.Warn("Cloud queue dispose error", ex); }
        try { CloudApi?.Dispose(); } catch { /* ignore */ }
        UnregisterHotkey();
        try { _overlay?.Close(); } catch { /* egal */ }
        try { ClipSound.Dispose(); } catch { /* egal */ }
        try { Settings.Save(); } catch (Exception ex) { Log.Warn("Settings could not be saved on exit", ex); }
        try { Engine.Dispose(); } catch (Exception ex) { Log.Warn("AudioEngine dispose error", ex); }
        try { _appIcon?.Dispose(); } catch { /* egal */ }
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }
        catch (InvalidOperationException) { /* Fenster wird geschlossen */ }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
