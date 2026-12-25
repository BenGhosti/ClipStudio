namespace ClipStudio.Core;

/// <summary>
/// Trennt Installationsordner (Programm) und Datenordner (Bibliothek, Config, Cache, Logs).
/// Der Datenordner ist frei wählbar und liegt NICHT im Installationsordner; ein kleiner Zeiger
/// unter %LOCALAPPDATA%\ClipStudio\location.txt merkt sich den gewählten Datenordner pro PC.
/// </summary>
public static class AppPaths
{
    public static string BootstrapDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipStudio");

    public static string LocationFile => Path.Combine(BootstrapDir, "location.txt");

    private static string _dataDir = BootstrapDir;

    static AppPaths()
    {
        try
        {
            if (File.Exists(LocationFile))
            {
                string dir = File.ReadAllText(LocationFile).Trim();
                if (!string.IsNullOrWhiteSpace(dir)) _dataDir = Path.GetFullPath(dir);
            }
        }
        catch
        {
            // Fallback auf Bootstrap-Ordner
        }
    }

    public static string DataDir => _dataDir;
    public static string ClipsDir => Path.Combine(_dataDir, "clips");
    public static string ConfigDir => Path.Combine(_dataDir, "config");
    public static string CacheDir => Path.Combine(_dataDir, "cache");
    public static string WorkRoot => Path.Combine(CacheDir, "work");
    public static string LogsDir => Path.Combine(_dataDir, "logs");
    public static string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public static string LibraryDbPath => Path.Combine(_dataDir, "library.db");

    /// <summary>Nur noch für Kompatibilität mit v1/Tests.</summary>
    public static string DefaultOutputDir
    {
        get
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (string.IsNullOrWhiteSpace(music)) music = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(music)) music = Environment.CurrentDirectory;
            return Path.Combine(music, "ClipStudio");
        }
    }

    /// <summary>Setzt den Datenordner (z.B. durch Setup-Assistent/Einstellungen) und merkt ihn sich.</summary>
    public static void SetDataDir(string directory, bool persist = true)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Datenordner fehlt.");
        _dataDir = Path.GetFullPath(directory);
        EnsureDirectories();
        if (persist)
        {
            try
            {
                Directory.CreateDirectory(BootstrapDir);
                File.WriteAllText(LocationFile, _dataDir);
            }
            catch (Exception ex)
            {
                Log.Warn("Datenordner-Zeiger konnte nicht gespeichert werden", ex);
            }
        }
    }

    public static bool IsDataDirConfigured()
    {
        try
        {
            return File.Exists(LocationFile) && !string.IsNullOrWhiteSpace(File.ReadAllText(LocationFile));
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(ClipsDir);
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(WorkRoot);
        Directory.CreateDirectory(LogsDir);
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
