namespace ClipStudio.Core;

public static class AppPaths
{
    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipStudio");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogsDir => Path.Combine(DataDir, "logs");
    public static string WorkRoot => Path.Combine(DataDir, "work");

    public static string DefaultOutputDir
    {
        get
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (string.IsNullOrWhiteSpace(music))
            {
                music = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
            if (string.IsNullOrWhiteSpace(music))
            {
                music = Environment.CurrentDirectory;
            }
            return Path.Combine(music, "ClipStudio");
        }
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(WorkRoot);
    }

    /// <summary>Entfernt liegengebliebene Arbeitsdateien einer früheren (abgestürzten) Sitzung.</summary>
    public static void CleanupWorkRoot()
    {
        try
        {
            if (!Directory.Exists(WorkRoot)) return;
            foreach (var dir in Directory.EnumerateDirectories(WorkRoot))
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* egal */ }
            }
            foreach (var file in Directory.EnumerateFiles(WorkRoot))
            {
                try { File.Delete(file); } catch { /* egal */ }
            }
        }
        catch
        {
            // Aufräumen darf den Start niemals verhindern.
        }
    }
}
