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
            MessageBox.Show("ClipStudio läuft bereits. Bitte öffne das vorhandene Fenster (ggf. im Infobereich der Taskleiste).",
                "ClipStudio", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetDefaultFont(Theme.FontBase);
        AppPaths.EnsureDirectories();
        AppPaths.CleanupWorkRoot();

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
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            Log.Error("Schwerer Fehler beim Start", ex);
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
