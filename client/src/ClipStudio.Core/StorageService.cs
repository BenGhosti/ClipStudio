namespace ClipStudio.Core;

public sealed class StorageStats
{
    public string DataDir { get; init; } = string.Empty;
    public string ClipsDir { get; init; } = string.Empty;
    public int ClipCount { get; init; }
    public long ClipsBytes { get; init; }
    public long ThumbsBytes { get; init; }
    public long CacheBytes { get; init; }
    public long LogsBytes { get; init; }
    public long DbBytes { get; init; }
    public long ThumbsFiles { get; init; }
    public long TotalBytes => ClipsBytes + CacheBytes + LogsBytes + DbBytes;
    public long FreeBytes { get; init; }
    public long DriveTotalBytes { get; init; }
    public bool DriveReady { get; init; }
}

public sealed class MoveDataResult
{
    public bool Success { get; init; }
    public string SourceDir { get; init; } = string.Empty;
    public string TargetDir { get; init; } = string.Empty;
    public long MovedBytes { get; init; }
    public int FilesMoved { get; init; }
    public List<string> Errors { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>
/// Speicherverwaltung: Belegung berechnen, Cache leeren, Datenordner verschieben (clips, library.db, config,
/// logs, cache) und den Index danach aus den MKVs neu aufbauen. Der Datenordner ist frei verschiebbar.
/// </summary>
public static class StorageService
{
    public static StorageStats GetStats(string dataDir)
    {
        dataDir = Path.GetFullPath(dataDir);
        string clipsDir = Path.Combine(dataDir, "clips");
        int count = 0;
        long clipsBytes = 0;
        try
        {
            if (Directory.Exists(clipsDir))
            {
                foreach (var f in Directory.EnumerateFiles(clipsDir, "*.mkv"))
                {
                    if (Path.GetFileName(f).StartsWith('.')) continue;
                    count++;
                    try { clipsBytes += new FileInfo(f).Length; } catch { /* ignore */ }
                }
            }
        }
        catch { /* ignore */ }

        long thumbsBytes = 0, thumbsFiles = 0;
        try
        {
            string thumbs = Path.Combine(dataDir, "cache", "thumbs");
            if (Directory.Exists(thumbs))
                foreach (var f in Directory.EnumerateFiles(thumbs)) { thumbsFiles++; try { thumbsBytes += new FileInfo(f).Length; } catch { /* ignore */ } }
        }
        catch { /* ignore */ }

        long cacheBytes = DirSize(Path.Combine(dataDir, "cache"));
        long logsBytes = DirSize(Path.Combine(dataDir, "logs"));
        long dbBytes = 0;
        foreach (var suffix in new[] { "library.db", "library.db-wal", "library.db-shm" })
        {
            try { var fi = new FileInfo(Path.Combine(dataDir, suffix)); if (fi.Exists) dbBytes += fi.Length; } catch { /* ignore */ }
        }

        long free = 0, total = 0;
        bool ready = false;
        try
        {
            string? root = Path.GetPathRoot(dataDir);
            if (!string.IsNullOrEmpty(root))
            {
                var di = new DriveInfo(root);
                if (di.IsReady) { ready = true; free = di.AvailableFreeSpace; total = di.TotalSize; }
            }
        }
        catch { /* ignore */ }

        return new StorageStats
        {
            DataDir = dataDir, ClipsDir = clipsDir, ClipCount = count, ClipsBytes = clipsBytes,
            ThumbsBytes = thumbsBytes, CacheBytes = cacheBytes, LogsBytes = logsBytes, DbBytes = dbBytes,
            ThumbsFiles = thumbsFiles, FreeBytes = free, DriveTotalBytes = total, DriveReady = ready
        };
    }

    private static long DirSize(string dir)
    {
        long sum = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { sum += new FileInfo(f).Length; } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
        return sum;
    }

    /// <summary>Leert den Cache (Arbeitsdateien + Vorschaubilder). Liefert die freigewordenen Bytes.</summary>
    public static long ClearCache(string dataDir)
    {
        dataDir = Path.GetFullPath(dataDir);
        long freed = 0;
        foreach (var sub in new[] { "work", "thumbs" })
        {
            string dir = Path.Combine(dataDir, "cache", sub);
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { long len = new FileInfo(f).Length; File.Delete(f); freed += len; } catch { /* ignore */ }
                }
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { /* ignore */ }
                }
            }
            catch { /* ignore */ }
        }
        return freed;
    }

    private static bool IsSameOrSubPath(string path, string root)
    {
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase)) return true;
        return p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verschiebt den kompletten Datenordner nach <paramref name="targetDir"/>. Innerhalb desselben Laufwerks
    /// wird verschoben (schnell), sonst kopiert und gelöscht. Vorhandene Dateien im Ziel werden zusammengeführt
    /// (Clips/Logs bekommen bei Namenskonflikt einen eindeutigen Namen; config/cache/library.db werden überschrieben).
    /// Der Quellordner wird danach gelöscht, sofern er leer ist. Der Index (library.db) wird NICHT angepasst –
    /// der Aufrufer sollte danach neu aufbauen.
    /// </summary>
    public static async Task<MoveDataResult> MoveDataFolderAsync(string sourceDir, string targetDir, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string src = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDir));
        string dst = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir));
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            return new MoveDataResult { Success = false, SourceDir = src, TargetDir = dst, Error = "Source and target folder are identical." };
        if (!Directory.Exists(src))
            return new MoveDataResult { Success = false, SourceDir = src, TargetDir = dst, Error = "Source folder does not exist: " + src };
        if (IsSameOrSubPath(dst, src) || IsSameOrSubPath(src, dst))
            return new MoveDataResult { Success = false, SourceDir = src, TargetDir = dst, Error = "The target folder must not be inside the source folder (or vice versa)." };
        if (string.IsNullOrWhiteSpace(Path.GetPathRoot(dst)) || !Directory.Exists(Path.GetPathRoot(dst)))
            return new MoveDataResult { Success = false, SourceDir = src, TargetDir = dst, Error = "Target drive does not exist." };

        return await Task.Run(() =>
        {
            var errors = new List<string>();
            long moved = 0;
            int files = 0;
            try
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            }
            catch { /* ignore */ }
            try
            {
                Directory.CreateDirectory(dst);
                progress?.Report("Preparing …");
                var entries = Directory.EnumerateFileSystemEntries(src).ToList();
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(entry);
                    string target = Path.Combine(dst, name);
                    if (Directory.Exists(entry))
                    {
                        bool overwrite = name.Equals("config", StringComparison.OrdinalIgnoreCase) || name.Equals("cache", StringComparison.OrdinalIgnoreCase);
                        string? skip = name.Equals("cache", StringComparison.OrdinalIgnoreCase) ? "work" : null;
                        progress?.Report("Moving " + name + " …");
                        MoveDirectoryMerge(entry, target, overwrite, skip, errors, ref moved, ref files, dst, ct);
                    }
                    else
                    {
                        progress?.Report("Moving " + name + " …");
                        try
                        {
                            long len = new FileInfo(entry).Length;
                            CopyThenDelete(entry, target, overwrite: true);
                            moved += len;
                            files++;
                        }
                        catch (Exception ex) { errors.Add(name + ": " + ex.Message); }
                    }
                }

                // Arbeitsordner (cache\work) im Quellordner aufräumen und leere Ordner löschen
                progress?.Report("Cleaning up old folder …");
                try { string work = Path.Combine(src, "cache", "work"); if (Directory.Exists(work)) Directory.Delete(work, true); } catch { /* ignore */ }
                try { DeleteEmptyDirs(src); } catch { /* ignore */ }
                try { if (Directory.Exists(src) && !Directory.EnumerateFileSystemEntries(src).Any()) Directory.Delete(src); } catch { /* ignore */ }
            }
            catch (OperationCanceledException)
            {
                return new MoveDataResult { Success = false, SourceDir = src, TargetDir = dst, MovedBytes = moved, FilesMoved = files, Errors = errors, Error = "Cancelled." };
            }
            catch (Exception ex)
            {
                return new MoveDataResult { Success = false, SourceDir = src, TargetDir = dst, MovedBytes = moved, FilesMoved = files, Errors = errors, Error = ex.Message };
            }
            bool ok = errors.Count == 0;
            return new MoveDataResult
            {
                Success = ok, SourceDir = src, TargetDir = dst, MovedBytes = moved, FilesMoved = files, Errors = errors,
                Error = ok ? null : $"{errors.Count} file(s) could not be moved (see log). Remaining files stay in the old folder."
            };
        }, ct).ConfigureAwait(false);
    }

    private static void MoveDirectoryMerge(string srcDir, string dstDir, bool overwrite, string? skipSubDir,
        List<string> errors, ref long moved, ref int files, string rootTarget, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Schneller Weg innerhalb desselben Laufwerks: Ziel existiert noch nicht → ganzen Ordner verschieben
        if (!Directory.Exists(dstDir) && skipSubDir == null)
        {
            try
            {
                long size = DirSize(srcDir);
                int count = 0;
                try { count = Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories).Count(); } catch { /* ignore */ }
                Directory.CreateDirectory(Path.GetDirectoryName(dstDir)!);
                Directory.Move(srcDir, dstDir);
                moved += size;
                files += count;
                return;
            }
            catch { /* anderes Laufwerk oder Ziel doch vorhanden → einzeln */ }
        }
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.EnumerateFiles(srcDir).ToList())
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            string target = Path.Combine(dstDir, name);
            try
            {
                long len = new FileInfo(file).Length;
                if (File.Exists(target))
                {
                    if (!overwrite)
                    {
                        long tlen = new FileInfo(target).Length;
                        if (tlen == len)
                        {
                            // Same name and size is not enough: only drop the source when the SHA-256 matches too.
                            string? shaSrc = CloudHash.TrySha256File(file);
                            string? shaDst = CloudHash.TrySha256File(target);
                            if (shaSrc != null && string.Equals(shaSrc, shaDst, StringComparison.OrdinalIgnoreCase))
                            {
                                File.Delete(file);
                                continue;
                            }
                        }
                        target = UniquePath(dstDir, name);
                    }
                }
                CopyThenDelete(file, target, overwrite);
                moved += len;
                files++;
            }
            catch (Exception ex) { errors.Add(name + ": " + ex.Message); }
        }
        foreach (var dir in Directory.EnumerateDirectories(srcDir).ToList())
        {
            string name = Path.GetFileName(dir);
            if (skipSubDir != null && name.Equals(skipSubDir, StringComparison.OrdinalIgnoreCase)) continue;
            MoveDirectoryMerge(dir, Path.Combine(dstDir, name), overwrite, null, errors, ref moved, ref files, rootTarget, ct);
        }
        try { if (!Directory.EnumerateFileSystemEntries(srcDir).Any()) Directory.Delete(srcDir); } catch { /* ignore */ }
    }

    private static void CopyThenDelete(string src, string dst, bool overwrite)
    {
        bool sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(src)), Path.GetPathRoot(Path.GetFullPath(dst)), StringComparison.OrdinalIgnoreCase);
        if (sameVolume)
        {
            try { File.Move(src, dst, overwrite); return; } catch (IOException) { /* fallback */ } catch (UnauthorizedAccessException) { /* fallback */ }
        }
        File.Copy(src, dst, overwrite);
        try { File.Delete(src); } catch { /* ignore */ }
    }

    private static string UniquePath(string dir, string fileName)
    {
        string baseName = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 10000; i++)
        {
            string candidate = Path.Combine(dir, $"{baseName}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    private static void DeleteEmptyDirs(string dir)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir).ToList())
        {
            DeleteEmptyDirs(sub);
            try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch { /* ignore */ }
        }
    }
}
