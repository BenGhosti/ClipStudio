using ClipStudio.Core;

namespace ClipStudio.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\ClipStudio_AudioClipper_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("ClipStudio läuft bereits. Bitte öffne das vorhandene Fenster (ggf. in der Taskleiste).",
                "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetDefaultFont(Theme.FontBase);

        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unerwarteter UI-Fehler", e.Exception);
            try
            {
                MessageBox.Show("Ein unerwarteter Fehler ist aufgetreten:\n\n" + e.Exception.Message + "\n\nDetails stehen im Log:\n" + Log.LogFilePath,
                    "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch
            {
                // ignorieren
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Unerwarteter Fehler", e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unbeobachteter Task-Fehler", e.Exception);
            e.SetObserved();
        };

        try
        {
            bool configured = AppPaths.IsDataDirConfigured();
            AppSettings settings = configured ? AppSettings.Load() : AppSettings.CreateDefault();
            bool firstRun = !configured || !settings.SetupCompleted;

            if (firstRun)
            {
                // Erster Start (nach dem Installer) oder Einrichtung noch nicht abgeschlossen:
                // Datenordner wählen und Quellen/Qualität/Hotkey/Sound/Overlay einrichten.
                var monitors = DxgiMonitorEnumerator.GetMonitors();
                string suggestion = configured && !string.Equals(AppPaths.DataDir, AppPaths.BootstrapDir, StringComparison.OrdinalIgnoreCase)
                    ? AppPaths.DataDir
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ClipStudioData");
                using var wizard = new SetupAssistantForm(suggestion, settings, monitors, isFirstRun: true, 0);
                if (wizard.ShowDialog() != DialogResult.OK)
                {
                    return; // Einrichtung abgebrochen – es wurde noch nichts dauerhaft verändert.
                }
                AppPaths.SetDataDir(wizard.SelectedDataDir);
                settings = wizard.ResultSettings;
                settings.SetupCompleted = true;
                settings.Normalize();
                settings.Save();
                MainForm.ApplyAutostart(settings.AutostartWithWindows);
            }

            AppPaths.EnsureDirectories();
            AppPaths.CleanupWorkRoot();
            Application.Run(new MainForm(settings));
        }
        catch (Exception ex)
        {
            try { Log.Error("Schwerer Fehler beim Start", ex); } catch { /* egal */ }
            try
            {
                MessageBox.Show("ClipStudio konnte nicht gestartet werden:\n\n" + ex.Message + "\n\nLog: " + Log.LogFilePath,
                    "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch
            {
                // ignorieren
            }
        }
    }
}
