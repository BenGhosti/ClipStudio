using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ClipStudio.Core;

public sealed class SyncProgress
{
    public int Done { get; init; }
    public int Total { get; init; }
    public string Current { get; init; } = string.Empty;
}

public sealed class SyncResult
{
    public int TotalFiles { get; init; }
    public int Probed { get; init; }
    public int Unchanged { get; init; }
    public int Removed { get; init; }
    public int Errors { get; init; }
}

/// <summary>
/// Bibliotheks-Cache (SQLite, library.db). Die einzige Quelle der Wahrheit sind die MKV-Dateien
/// im flachen clips\-Ordner; die DB ist jederzeit vollständig aus den MKV-Tags neu aufbaubar.
/// </summary>
public sealed class LibraryService
{
    private readonly string _dataDir;
    private readonly string _clipsDir;
    private readonly string _ffmpegPath;
    private readonly string _ffprobePath;
    private readonly string _dbPath;
    private readonly string _connectionString;
    private readonly object _dbLock = new();

    public LibraryService(string dataDir, string ffmpegPath, string ffprobePath)
    {
        _dataDir = Path.GetFullPath(dataDir);
        _clipsDir = Path.Combine(_dataDir, "clips");
        _ffmpegPath = ffmpegPath;
        _ffprobePath = ffprobePath;
        _dbPath = Path.Combine(_dataDir, "library.db");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Shared }.ToString();
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_clipsDir);
        EnsureSchema();
    }

    public string ClipsDir => _clipsDir;
    public string DataDir => _dataDir;
    public string LibraryDbPath => _dbPath;

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private const string ClipsTableSql = """
        CREATE TABLE IF NOT EXISTS clips (
            id TEXT PRIMARY KEY, file_name TEXT NOT NULL, title TEXT NOT NULL, recorded_utc TEXT NOT NULL,
            offset_min INTEGER NOT NULL, duration REAL NOT NULL, mode TEXT NOT NULL, source TEXT NOT NULL,
            monitors TEXT NOT NULL, video_tracks INTEGER NOT NULL, audio_tracks INTEGER NOT NULL,
            video_titles TEXT NOT NULL, audio_titles TEXT NOT NULL, video_codec TEXT NOT NULL,
            audio_codec TEXT NOT NULL, encoder TEXT NOT NULL, width INTEGER NOT NULL, height INTEGER NOT NULL,
            fps REAL NOT NULL, bitrate REAL NOT NULL, size_bytes INTEGER NOT NULL, mtime_ticks INTEGER NOT NULL,
            medal_source_id TEXT, original_file_name TEXT, original_path TEXT,
            extra_json TEXT NOT NULL DEFAULT '{}', updated_utc TEXT NOT NULL,
            sha256 TEXT, pinned INTEGER NOT NULL DEFAULT 0,
            category TEXT NOT NULL DEFAULT '', tags TEXT NOT NULL DEFAULT '', hidden INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS idx_clips_recorded ON clips(recorded_utc);
        CREATE INDEX IF NOT EXISTS idx_clips_medal ON clips(medal_source_id);
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);
        """;

    private void EnsureSchema()
    {
        lock (_dbLock)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = ClipsTableSql;
                cmd.ExecuteNonQuery();
                EnsureColumns(conn);
            }
            catch (Exception ex)
            {
                // Beschädigte Cache-DB löschen und neu anlegen (Quelle sind immer die MKVs).
                Log.Warn("library.db is corrupt – recreating it: " + ex.Message);
                try { SqliteConnection.ClearAllPools(); } catch { /* egal */ }
                try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { /* egal */ }
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = ClipsTableSql;
                cmd.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Schema-Migration: ergänzt Spalten, die in älteren library.db-Dateien fehlen.</summary>
    private static void EnsureColumns(SqliteConnection conn)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = conn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(clips);";
            using var r = info.ExecuteReader();
            while (r.Read()) cols.Add(r.GetString(1));
        }
        if (!cols.Contains("sha256"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE clips ADD COLUMN sha256 TEXT;";
            alter.ExecuteNonQuery();
        }
        if (!cols.Contains("pinned"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE clips ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }
        if (!cols.Contains("category"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE clips ADD COLUMN category TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }
        if (!cols.Contains("tags"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE clips ADD COLUMN tags TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }
        if (!cols.Contains("hidden"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE clips ADD COLUMN hidden INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }
    }

    public void Upsert(LibraryClip c)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            UpsertCore(conn, c);
        }
    }

    private static void UpsertCore(SqliteConnection conn, LibraryClip c)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clips (id, file_name, title, recorded_utc, offset_min, duration, mode, source, monitors,
                video_tracks, audio_tracks, video_titles, audio_titles, video_codec, audio_codec, encoder,
                width, height, fps, bitrate, size_bytes, mtime_ticks, medal_source_id, original_file_name, original_path, extra_json, updated_utc, sha256, pinned, category, tags, hidden)
            VALUES ($id, $file_name, $title, $recorded_utc, $offset_min, $duration, $mode, $source, $monitors,
                $video_tracks, $audio_tracks, $video_titles, $audio_titles, $video_codec, $audio_codec, $encoder,
                $width, $height, $fps, $bitrate, $size_bytes, $mtime_ticks, $medal_source_id, $original_file_name, $original_path, $extra_json, $updated_utc, $sha256, $pinned, $category, $tags, $hidden)
            ON CONFLICT(id) DO UPDATE SET
                file_name=excluded.file_name, title=excluded.title, recorded_utc=excluded.recorded_utc, offset_min=excluded.offset_min,
                duration=excluded.duration, mode=excluded.mode, source=excluded.source, monitors=excluded.monitors,
                video_tracks=excluded.video_tracks, audio_tracks=excluded.audio_tracks, video_titles=excluded.video_titles,
                audio_titles=excluded.audio_titles, video_codec=excluded.video_codec, audio_codec=excluded.audio_codec,
                encoder=excluded.encoder, width=excluded.width, height=excluded.height, fps=excluded.fps, bitrate=excluded.bitrate,
                size_bytes=excluded.size_bytes, mtime_ticks=excluded.mtime_ticks, medal_source_id=excluded.medal_source_id,
                original_file_name=excluded.original_file_name, original_path=excluded.original_path, extra_json=excluded.extra_json, updated_utc=excluded.updated_utc,
                sha256=CASE WHEN excluded.sha256 IS NOT NULL AND excluded.sha256 <> '' THEN excluded.sha256 ELSE sha256 END,
                category=excluded.category, tags=excluded.tags, hidden=excluded.hidden;
            """;
        cmd.Parameters.AddWithValue("$id", c.Id);
        cmd.Parameters.AddWithValue("$file_name", c.FileName);
        cmd.Parameters.AddWithValue("$title", c.Title);
        cmd.Parameters.AddWithValue("$recorded_utc", c.RecordedAtUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$offset_min", c.RecordedOffsetMinutes);
        cmd.Parameters.AddWithValue("$duration", c.DurationSeconds);
        cmd.Parameters.AddWithValue("$mode", c.Mode);
        cmd.Parameters.AddWithValue("$source", c.Source);
        cmd.Parameters.AddWithValue("$monitors", c.Monitors);
        cmd.Parameters.AddWithValue("$video_tracks", c.VideoTracks);
        cmd.Parameters.AddWithValue("$audio_tracks", c.AudioTracks);
        cmd.Parameters.AddWithValue("$video_titles", c.VideoTitles);
        cmd.Parameters.AddWithValue("$audio_titles", c.AudioTitles);
        cmd.Parameters.AddWithValue("$video_codec", c.VideoCodec);
        cmd.Parameters.AddWithValue("$audio_codec", c.AudioCodec);
        cmd.Parameters.AddWithValue("$encoder", c.Encoder);
        cmd.Parameters.AddWithValue("$width", c.Width);
        cmd.Parameters.AddWithValue("$height", c.Height);
        cmd.Parameters.AddWithValue("$fps", c.Fps);
        cmd.Parameters.AddWithValue("$bitrate", c.BitrateMbps);
        cmd.Parameters.AddWithValue("$size_bytes", c.SizeBytes);
        cmd.Parameters.AddWithValue("$mtime_ticks", c.MtimeUtcTicks);
        cmd.Parameters.AddWithValue("$medal_source_id", (object?)c.MedalSourceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$original_file_name", (object?)c.OriginalFileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$original_path", (object?)c.OriginalPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$extra_json", string.IsNullOrWhiteSpace(c.ExtraJson) ? "{}" : c.ExtraJson);
        cmd.Parameters.AddWithValue("$updated_utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$sha256", (object?)c.Sha256 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pinned", c.Pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$category", c.Category ?? string.Empty);
        cmd.Parameters.AddWithValue("$tags", c.Tags ?? string.Empty);
        cmd.Parameters.AddWithValue("$hidden", c.Hidden ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stores the SHA-256 of the bytes that the cloud server confirmed for this clip.</summary>
    public void MarkUploaded(string clipId, string sha256)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET sha256=$sha WHERE id=$id;";
            cmd.Parameters.AddWithValue("$sha", sha256);
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetPinned(string clipId, bool pinned)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET pinned=$p WHERE id=$id;";
            cmd.Parameters.AddWithValue("$p", pinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Removes the local replica (file, thumbnails and library row). With <paramref name="toRecycleBin"/> the MKV
    /// is moved to the Windows Recycle Bin (explicit user delete); eviction/free-up deletes permanently.
    /// </summary>
    public bool DeleteLocalClip(string clipId, bool toRecycleBin = false)
    {
        var clip = GetById(clipId);
        if (clip == null) return false;
        string path = Path.Combine(_clipsDir, clip.FileName);
        try
        {
            if (File.Exists(path))
            {
                bool recycled = toRecycleBin && RecycleBin.TrySend(path);
                if (!recycled)
                {
                    if (toRecycleBin && File.Exists(path))
                    {
                        // Recycle Bin unavailable (e.g. network folder): fall back to permanent delete only if requested.
                        Log.Warn("Clip could not be moved to the Recycle Bin – deleting permanently: " + path);
                    }
                    File.Delete(path);
                }
            }
        }
        catch (Exception ex) { Log.Warn("Local clip file could not be deleted: " + path, ex); return false; }
        ThumbnailService.DeleteForClip(_dataDir, clipId);
        try
        {
            string cloudCache = Path.Combine(_dataDir, "cache", "cloud", "playback", clipId + ".mkv");
            if (File.Exists(cloudCache)) File.Delete(cloudCache);
        }
        catch { /* ignore */ }
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clips WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.ExecuteNonQuery();
        }
        return true;
    }

    /// <summary>Synchronisiert die DB mit den MKV-Dateien im clips-Ordner (inkrementell, ohne erneutes ffprobe bei unveränderten Dateien).</summary>
    public async Task<SyncResult> SyncAsync(IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_ffprobePath) || !File.Exists(_ffprobePath))
            throw new InvalidOperationException("ffprobe was not found – the library cannot be read.");
        Directory.CreateDirectory(_clipsDir);
        EnsureSchema();
        CleanupOrphanedTempFiles();

        // Temp-/Arbeitsdateien (beginnen mit "." oder enden auf .tmp.mkv) sind keine Bibliotheks-Clips.
        var files = Directory.GetFiles(_clipsDir, "*.mkv", SearchOption.TopDirectoryOnly)
            .Where(f => !Path.GetFileName(f).StartsWith('.') && !f.EndsWith(".tmp.mkv", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var existing = GetAll().ToDictionary(c => c.FileName, StringComparer.OrdinalIgnoreCase);
        var fileNames = new HashSet<string>(files.Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);

        var toProbe = new List<string>();
        int unchanged = 0;
        foreach (var f in files)
        {
            var fi = new InfoLite(f);
            if (existing.TryGetValue(fi.Name, out var row) && row.SizeBytes == fi.Length && row.MtimeUtcTicks == fi.LastWriteTimeUtcTicks)
            {
                unchanged++;
            }
            else
            {
                toProbe.Add(f);
            }
        }

        var probed = new System.Collections.Concurrent.ConcurrentBag<LibraryClip>();
        var failedNames = new System.Collections.Concurrent.ConcurrentBag<string>();
        int done = 0;
        int total = toProbe.Count;
        using var sem = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
        var tasks = toProbe.Select(async f =>
        {
            await sem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var clip = await MkvProbe.ProbeAsync(_ffprobePath, f, ct).ConfigureAwait(false);
                if (clip != null) probed.Add(clip);
                else failedNames.Add(Path.GetFileName(f));
                int d = Interlocked.Increment(ref done);
                progress?.Report(new SyncProgress { Done = d, Total = total, Current = Path.GetFileName(f) });
            }
            finally { sem.Release(); }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);

        foreach (var clip in probed) Upsert(clip);

        // Zeilen löschen, deren Dateien nicht mehr existieren (Umbenennungen wurden über die ID aktualisiert).
        var failedSet = new HashSet<string>(failedNames, StringComparer.OrdinalIgnoreCase);
        var keep = new HashSet<string>(fileNames, StringComparer.OrdinalIgnoreCase);
        foreach (var fn in failedSet) keep.Add(fn);
        int removed = 0;
        lock (_dbLock)
        {
            using var conn = Open();
            foreach (var row in existing.Values)
            {
                if (keep.Contains(row.FileName)) continue;
                using var del = conn.CreateCommand();
                // Nur den alten Eintrag löschen: wurde die Datei umbenannt, hat Upsert die Zeile mit
                // derselben ID bereits auf den neuen Dateinamen aktualisiert (file_name passt nicht mehr).
                del.CommandText = "DELETE FROM clips WHERE id=$id AND file_name=$fn;";
                del.Parameters.AddWithValue("$id", row.Id);
                del.Parameters.AddWithValue("$fn", row.FileName);
                removed += del.ExecuteNonQuery();
            }
        }

        return new SyncResult { TotalFiles = files.Length, Probed = probed.Count, Unchanged = unchanged, Removed = removed, Errors = failedNames.Count };
    }

    /// <summary>
    /// Entfernt liegengebliebene Temp-Dateien (z. B. von einem abgebrochenen Import/Retag) aus dem clips-Ordner.
    /// Aktuell laufende Importe sind jünger als 10 Minuten und werden nicht angefasst.
    /// </summary>
    private void CleanupOrphanedTempFiles()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-10);
            foreach (var f in Directory.EnumerateFiles(_clipsDir))
            {
                string name = Path.GetFileName(f);
                bool temp = name.StartsWith('.') || name.EndsWith(".tmp.mkv", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp.jpg", StringComparison.OrdinalIgnoreCase);
                if (!temp) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(f) < cutoff)
                    {
                        File.Delete(f);
                        Log.Info("Removed stale temp file: " + name);
                    }
                }
                catch { /* noch in Benutzung */ }
            }
        }
        catch { /* ignore */ }
    }

    /// <summary>Vollständiger Neuaufbau der DB ausschließlich aus den MKV-Dateien.</summary>
    public async Task<SyncResult> RebuildAsync(IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clips;";
            cmd.ExecuteNonQuery();
        }
        return await SyncAsync(progress, ct).ConfigureAwait(false);
    }

    public List<LibraryClip> GetAll()
    {
        var list = new List<LibraryClip>();
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM clips ORDER BY recorded_utc DESC, title COLLATE NOCASE;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadRow(r));
        }
        FillPaths(list);
        return list;
    }

    public LibraryClip? GetById(string id)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM clips WHERE id=$id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var clip = ReadRow(r);
            clip.FilePath = Path.Combine(_clipsDir, clip.FileName);
            return clip;
        }
    }

    public LibraryClip? GetByFileName(string fileName)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM clips WHERE file_name=$f COLLATE NOCASE LIMIT 1;";
            cmd.Parameters.AddWithValue("$f", fileName);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var clip = ReadRow(r);
            clip.FilePath = Path.Combine(_clipsDir, clip.FileName);
            return clip;
        }
    }

    public LibraryClip? GetByMedalSourceId(string medalSourceId)
    {
        lock (_dbLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM clips WHERE medal_source_id=$m LIMIT 1;";
            cmd.Parameters.AddWithValue("$m", medalSourceId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var clip = ReadRow(r);
            clip.FilePath = Path.Combine(_clipsDir, clip.FileName);
            return clip;
        }
    }

    private static LibraryClip ReadRow(SqliteDataReader r)
    {
        static string Str(SqliteDataReader rd, string name) { int i = rd.GetOrdinal(name); return rd.IsDBNull(i) ? string.Empty : rd.GetString(i); }
        static string? StrN(SqliteDataReader rd, string name) { int i = rd.GetOrdinal(name); return rd.IsDBNull(i) ? null : rd.GetString(i); }
        static int Int(SqliteDataReader rd, string name) { int i = rd.GetOrdinal(name); return rd.IsDBNull(i) ? 0 : rd.GetInt32(i); }
        static double Dbl(SqliteDataReader rd, string name) { int i = rd.GetOrdinal(name); return rd.IsDBNull(i) ? 0 : rd.GetDouble(i); }
        static long Lng(SqliteDataReader rd, string name) { int i = rd.GetOrdinal(name); return rd.IsDBNull(i) ? 0 : rd.GetInt64(i); }
        DateTimeOffset utc;
        if (!DateTimeOffset.TryParse(Str(r, "recorded_utc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc))
            utc = DateTimeOffset.UtcNow;
        return new LibraryClip
        {
            Id = Str(r, "id"),
            FileName = Str(r, "file_name"),
            FilePath = string.Empty,
            Title = Str(r, "title"),
            RecordedAtUtc = utc,
            RecordedOffsetMinutes = Int(r, "offset_min"),
            DurationSeconds = Dbl(r, "duration"),
            Mode = Str(r, "mode"),
            Source = Str(r, "source"),
            Monitors = Str(r, "monitors"),
            VideoTracks = Int(r, "video_tracks"),
            AudioTracks = Int(r, "audio_tracks"),
            VideoTitles = Str(r, "video_titles"),
            AudioTitles = Str(r, "audio_titles"),
            VideoCodec = Str(r, "video_codec"),
            AudioCodec = Str(r, "audio_codec"),
            Encoder = Str(r, "encoder"),
            Width = Int(r, "width"),
            Height = Int(r, "height"),
            Fps = Dbl(r, "fps"),
            BitrateMbps = Dbl(r, "bitrate"),
            SizeBytes = Lng(r, "size_bytes"),
            MtimeUtcTicks = Lng(r, "mtime_ticks"),
            MedalSourceId = StrN(r, "medal_source_id"),
            OriginalFileName = StrN(r, "original_file_name"),
            OriginalPath = StrN(r, "original_path"),
            ExtraJson = Str(r, "extra_json") is { Length: > 0 } extra ? extra : "{}",
            Sha256 = StrN(r, "sha256"),
            Pinned = Int(r, "pinned") != 0,
            Category = Str(r, "category"),
            Tags = Str(r, "tags"),
            Hidden = Int(r, "hidden") != 0
        };
    }

    /// <summary>Ergänzt FilePath anhand des clips-Ordners (die DB speichert relative Dateinamen).</summary>
    public void FillPaths(IEnumerable<LibraryClip> clips)
    {
        foreach (var c in clips) c.FilePath = Path.Combine(_clipsDir, c.FileName);
    }

    public async Task<LibraryClip?> ProbeFileAsync(string filePath)
    {
        var clip = await MkvProbe.ProbeAsync(_ffprobePath, filePath).ConfigureAwait(false);
        if (clip != null)
        {
            clip.FilePath = Path.GetFullPath(filePath);
            Upsert(clip);
        }
        return clip;
    }

    /// <summary>
    /// Trims a local master MKV to [startSeconds, endSeconds] – frame-accurate re-encode of all video/audio tracks
    /// (H.264 + AAC) – and overwrites the original file in place. Metadata tags, stream titles and the clip ID are kept;
    /// the duration tag and the library index are updated. The original is only replaced after the new file was
    /// written and verified with ffprobe.
    /// </summary>
    public async Task<LibraryClip> TrimAsync(LibraryClip clip, double startSeconds, double endSeconds, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (clip == null) throw new ArgumentNullException(nameof(clip));
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath)) throw new InvalidOperationException("FFmpeg was not found.");
        string currentPath = Path.Combine(_clipsDir, clip.FileName);
        if (!File.Exists(currentPath) && !string.IsNullOrWhiteSpace(clip.FilePath) && File.Exists(clip.FilePath)) currentPath = clip.FilePath;
        if (!File.Exists(currentPath)) throw new FileNotFoundException("Clip file not found.", currentPath);
        if (string.IsNullOrWhiteSpace(_ffprobePath) || !File.Exists(_ffprobePath)) throw new InvalidOperationException("ffprobe was not found.");

        double duration = clip.DurationSeconds;
        if (duration <= 0.05)
        {
            var probed = await MkvProbe.ProbeAsync(_ffprobePath, currentPath, ct).ConfigureAwait(false);
            if (probed != null) duration = probed.DurationSeconds;
        }
        if (duration <= 0.05) throw new InvalidOperationException("The clip duration is unknown.");
        startSeconds = Math.Clamp(startSeconds, 0, Math.Max(0, duration - 0.2));
        endSeconds = Math.Clamp(endSeconds, 0, duration);
        double newDuration = endSeconds - startSeconds;
        if (newDuration < 0.2) throw new InvalidOperationException("The trimmed clip must be at least 0.2 seconds long.");
        if (startSeconds < 0.02 && endSeconds > duration - 0.02) throw new InvalidOperationException("Nothing to trim - the whole clip is selected.");

        string tempPath = Path.Combine(_clipsDir, "." + clip.FileName + ".trim.tmp.mkv");
        string durTag = newDuration.ToString("0.000", CultureInfo.InvariantCulture);
        string startText = startSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        string lengthText = newDuration.ToString("0.###", CultureInfo.InvariantCulture);
        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
            "-ss", startText,
            "-i", currentPath,
            "-t", lengthText,
            "-map", "0:v?", "-map", "0:a?",
            "-map_metadata", "0", "-map_chapters", "-1",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "192k",
            "-metadata", ClipTagNames.Duration + "=" + durTag,
            "-f", "matroska", tempPath
        };
        progress?.Report($"Trimming clip: cutting {startText}s to {endSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s (re-encoding video/audio) ...");
        try
        {
            await ClipFinalizer.RunFfmpegAsync(_ffmpegPath, args, "Trimming clip", ct).ConfigureAwait(false);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length < 512) throw new InvalidOperationException("Trimming produced an empty file.");
            var check = await MkvProbe.ProbeAsync(_ffprobePath, tempPath, ct).ConfigureAwait(false);
            if (check == null || check.VideoTracks + check.AudioTracks <= 0) throw new InvalidOperationException("The trimmed clip could not be read.");
            if (check.DurationSeconds <= 0.05 || Math.Abs(check.DurationSeconds - newDuration) > Math.Max(1.0, newDuration * 0.25))
                Log.Warn($"Trimmed duration differs from requested range: expected {newDuration:0.00}s, probed {check.DurationSeconds:0.00}s");
            progress?.Report("Trimming clip: replacing the original file ...");
            File.Move(tempPath, currentPath, overwrite: true);
            var updated = await MkvProbe.ProbeAsync(_ffprobePath, currentPath, ct).ConfigureAwait(false)
                          ?? throw new InvalidOperationException("Clip could not be read after trimming.");
            updated.FilePath = currentPath;
            updated.Pinned = clip.Pinned;
            updated.Sha256 = null; // content changed - cloud verification/upload must run again
            Upsert(updated);
            Log.Info($"Clip trimmed: {updated.FileName} -> {updated.DurationSeconds:0.00}s ({updated.SizeBytes} bytes)");
            return updated;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore */ }
        }
    }

    /// <summary>Titel ändern: MKV-Tags per Stream-Copy-Remux aktualisieren, Datei umbenennen, DB aktualisieren.</summary>
    public async Task<LibraryClip> RetagAndRenameAsync(LibraryClip clip, string newTitle)
    {
        newTitle = string.IsNullOrWhiteSpace(newTitle) ? "Clip" : newTitle.Trim();
        newTitle = ClipNaming.TruncateTitle(newTitle, 120).Trim();
        if (newTitle.Length == 0) newTitle = "Clip";
        string currentPath = Path.Combine(_clipsDir, clip.FileName);
        if (!File.Exists(currentPath)) throw new FileNotFoundException("Clip file not found.", currentPath);
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath)) throw new InvalidOperationException("FFmpeg was not found.");

        string tempPath = Path.Combine(_clipsDir, "." + clip.FileName + ".retag.tmp.mkv");
        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
            "-i", currentPath,
            "-map", "0", "-map_metadata", "0", "-map_chapters", "0", "-c", "copy",
            "-metadata", "title=" + newTitle, "-metadata", "CLIPSTUDIO_TITLE=" + newTitle,
            "-f", "matroska", tempPath
        };
        try
        {
            await ClipFinalizer.RunFfmpegAsync(_ffmpegPath, args, "Updating title").ConfigureAwait(false);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) throw new InvalidOperationException("Retag failed.");
            File.Move(tempPath, currentPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* egal */ }
        }

        // Neuer Dateiname nach Schema (Zeit_Titel_ID.mkv)
        string desired = ClipNaming.BuildFileName(clip.RecordedAtLocal, newTitle, clip.Id);
        string newPath = currentPath;
        if (!string.Equals(Path.GetFileName(currentPath), desired, StringComparison.OrdinalIgnoreCase))
        {
            string candidate = ClipNaming.GetUniqueFilePath(_clipsDir, desired);
            if (string.Equals(candidate, currentPath, StringComparison.OrdinalIgnoreCase)) candidate = ClipNaming.GetUniqueFilePath(_clipsDir, desired);
            File.Move(currentPath, candidate);
            newPath = candidate;
        }

        // Datei wurde durch Remux neu geschrieben -> neu einlesen.
        var updated = await MkvProbe.ProbeAsync(_ffprobePath, newPath).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("Clip could not be read after the title change.");
        updated.FilePath = newPath;
        Upsert(updated);
        return updated;
    }

    /// <summary>
    /// Stores category, tags and the hidden flag in the MKV tags (stream copy, original overwritten in place after
    /// verification) and updates the library index.
    /// </summary>
    public async Task<LibraryClip> UpdateClipMetadataAsync(LibraryClip clip, string? category, string? tags, bool hidden, CancellationToken ct = default)
    {
        if (clip == null) throw new ArgumentNullException(nameof(clip));
        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath)) throw new InvalidOperationException("FFmpeg was not found.");
        string categoryNorm = ClipOrganization.NormalizeCategory(category);
        string tagsNorm = ClipOrganization.NormalizeTags(tags);
        string currentPath = Path.Combine(_clipsDir, clip.FileName);
        if (!File.Exists(currentPath) && !string.IsNullOrWhiteSpace(clip.FilePath) && File.Exists(clip.FilePath)) currentPath = clip.FilePath;
        if (!File.Exists(currentPath)) throw new FileNotFoundException("Clip file not found.", currentPath);
        string tempPath = Path.Combine(_clipsDir, "." + clip.FileName + ".meta.tmp.mkv");
        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
            "-i", currentPath,
            "-map", "0", "-map_metadata", "0", "-map_chapters", "0", "-c", "copy",
            "-metadata", ClipTagNames.Category + "=" + categoryNorm,
            "-metadata", ClipTagNames.Tags + "=" + tagsNorm,
            "-metadata", ClipTagNames.Hidden + "=" + (hidden ? "1" : "0"),
            "-f", "matroska", tempPath
        };
        try
        {
            await ClipFinalizer.RunFfmpegAsync(_ffmpegPath, args, "Updating category and tags", ct).ConfigureAwait(false);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) throw new InvalidOperationException("Metadata update failed.");
            File.Move(tempPath, currentPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore */ }
        }

        var fi = new FileInfo(currentPath);
        clip.FilePath = currentPath;
        clip.Category = categoryNorm;
        clip.Tags = tagsNorm;
        clip.Hidden = hidden;
        clip.SizeBytes = fi.Length;
        clip.MtimeUtcTicks = fi.LastWriteTimeUtc.Ticks;
        Upsert(clip);
        return clip;
    }

    private sealed class InfoLite
    {
        public string Name { get; }
        public long Length { get; }
        public long LastWriteTimeUtcTicks { get; }
        public InfoLite(string path)
        {
            var fi = new FileInfo(path);
            Name = fi.Name;
            Length = fi.Length;
            LastWriteTimeUtcTicks = fi.LastWriteTimeUtc.Ticks;
        }
    }
}
