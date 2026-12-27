using ClipStudio.Cloud.Auth;
using Microsoft.Data.Sqlite;

namespace ClipStudio.Cloud.Data;

/// <summary>SQLite database (WAL) with schema bootstrap; all repositories open short-lived connections.</summary>
public sealed class CloudDb
{
    private readonly string _connectionString;

    public string DbPath { get; }

    public CloudDb(CloudOptions options)
    {
        string dir = Path.Combine(options.DataApp, "db");
        Directory.CreateDirectory(dir);
        DbPath = Path.Combine(dir, "cloud.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true,
            DefaultTimeout = 30
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public void Initialize()
    {
        using var conn = Open();
        using (var wal = conn.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = Schema;
            cmd.ExecuteNonQuery();
        }
        using (var ver = conn.CreateCommand())
        {
            ver.CommandText = "PRAGMA user_version=1; INSERT OR IGNORE INTO meta(key,value) VALUES('schema_version','1');";
            ver.ExecuteNonQuery();
        }
    }

    /// <summary>Creates the admin account from the environment only when no user exists yet.</summary>
    public void BootstrapAdmin(string username, string? password)
    {
        using var conn = Open();
        long count;
        using (var c = conn.CreateCommand())
        {
            c.CommandText = "SELECT COUNT(*) FROM users;";
            count = Convert.ToInt64(c.ExecuteScalar());
        }
        if (count > 0) return;
        if (string.IsNullOrWhiteSpace(username)) username = "admin";
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
            throw new InvalidOperationException("CLIPSTUDIO__ADMIN_PASSWORD is required on first start and must be at least 12 characters long.");
        if (password.Contains("change-me", StringComparison.OrdinalIgnoreCase) || password.Contains("changeme", StringComparison.OrdinalIgnoreCase) || password.Equals("password", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("CLIPSTUDIO__ADMIN_PASSWORD still contains the placeholder value - set a real random password in .env.");
        using var ins = conn.CreateCommand();
        ins.CommandText = "INSERT INTO users(username,password_hash,role,created_at) VALUES(@u,@p,'admin',@t);";
        ins.Parameters.AddWithValue("@u", username.Trim());
        ins.Parameters.AddWithValue("@p", PasswordHasher.Hash(password));
        ins.Parameters.AddWithValue("@t", CloudTime.NowIso());
        ins.ExecuteNonQuery();
    }

    public string GetOrCreateShareKey()
    {
        using var conn = Open();
        using (var sel = conn.CreateCommand())
        {
            sel.CommandText = "SELECT value FROM meta WHERE key='share_key';";
            if (sel.ExecuteScalar() is string existing && !string.IsNullOrWhiteSpace(existing)) return existing;
        }
        string key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using var ins = conn.CreateCommand();
        ins.CommandText = "INSERT OR REPLACE INTO meta(key,value) VALUES('share_key',@v);";
        ins.Parameters.AddWithValue("@v", key);
        ins.ExecuteNonQuery();
        return key;
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS meta(
            key TEXT PRIMARY KEY,
            value TEXT
        );

        CREATE TABLE IF NOT EXISTS users(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            username TEXT UNIQUE NOT NULL,
            password_hash TEXT NOT NULL,
            role TEXT NOT NULL DEFAULT 'admin',
            created_at TEXT,
            last_login_at TEXT
        );

        CREATE TABLE IF NOT EXISTS sessions(
            id TEXT PRIMARY KEY,
            user_id INTEGER NOT NULL,
            token_hash TEXT UNIQUE NOT NULL,
            csrf_token TEXT NOT NULL,
            created_at TEXT,
            expires_at TEXT,
            last_seen_at TEXT,
            ip TEXT,
            user_agent TEXT
        );

        CREATE TABLE IF NOT EXISTS devices(
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            platform TEXT,
            token_hash TEXT UNIQUE NOT NULL,
            token_prefix TEXT NOT NULL,
            created_at TEXT,
            created_by TEXT,
            last_seen_at TEXT,
            last_ip TEXT,
            revoked_at TEXT
        );

        CREATE TABLE IF NOT EXISTS clips(
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            recorded_utc TEXT,
            recorded_offset_min INTEGER,
            duration REAL,
            mode TEXT,
            source TEXT,
            monitors TEXT,
            video_tracks INTEGER,
            audio_tracks INTEGER,
            video_titles TEXT,
            audio_titles TEXT,
            video_codec TEXT,
            audio_codec TEXT,
            encoder TEXT,
            width INTEGER,
            height INTEGER,
            fps REAL,
            bitrate REAL,
            size_bytes INTEGER NOT NULL,
            sha256 TEXT NOT NULL,
            device_id TEXT,
            device_name TEXT,
            original_file_name TEXT,
            medal_source_id TEXT,
            tags_json TEXT NOT NULL DEFAULT '{}',
            uploaded_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            version INTEGER NOT NULL DEFAULT 1,
            pending_retag INTEGER NOT NULL DEFAULT 0,
            deleted_at TEXT,
            purged_at TEXT,
            trash_path TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_clips_updated ON clips(updated_at);
        CREATE INDEX IF NOT EXISTS ix_clips_recorded ON clips(recorded_utc);
        CREATE INDEX IF NOT EXISTS ix_clips_device ON clips(device_id);

        CREATE TABLE IF NOT EXISTS thumbs(
            clip_id TEXT PRIMARY KEY,
            state TEXT,
            file_name TEXT,
            width INTEGER,
            height INTEGER,
            created_at TEXT,
            error TEXT
        );

        CREATE TABLE IF NOT EXISTS proxies(
            clip_id TEXT NOT NULL,
            video_track INTEGER NOT NULL,
            audio_track INTEGER NOT NULL,
            state TEXT,
            progress REAL DEFAULT 0,
            file_name TEXT,
            codec TEXT,
            encoder TEXT,
            size_bytes INTEGER,
            created_at TEXT,
            last_access_at TEXT,
            error TEXT,
            PRIMARY KEY(clip_id, video_track, audio_track)
        );

        CREATE TABLE IF NOT EXISTS jobs(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind TEXT NOT NULL,
            clip_id TEXT,
            payload TEXT,
            state TEXT NOT NULL DEFAULT 'queued',
            attempts INTEGER NOT NULL DEFAULT 0,
            created_at TEXT,
            started_at TEXT,
            run_after TEXT,
            finished_at TEXT,
            error TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_jobs_state ON jobs(state, id);

        CREATE TABLE IF NOT EXISTS share_links(
            id TEXT PRIMARY KEY,
            clip_id TEXT NOT NULL,
            token_hash TEXT UNIQUE NOT NULL,
            token_prefix TEXT NOT NULL,
            token_cipher TEXT,
            created_at TEXT,
            created_by TEXT,
            expires_at TEXT,
            pin_hash TEXT,
            revoked_at TEXT,
            view_count INTEGER NOT NULL DEFAULT 0,
            last_view_at TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_share_clip ON share_links(clip_id);

        CREATE TABLE IF NOT EXISTS share_views(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            share_id TEXT NOT NULL,
            at TEXT,
            ip_hash TEXT,
            user_agent TEXT
        );

        CREATE TABLE IF NOT EXISTS share_sessions(
            id TEXT PRIMARY KEY,
            share_id TEXT NOT NULL,
            token_hash TEXT UNIQUE NOT NULL,
            created_at TEXT,
            expires_at TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_share_sessions_share ON share_sessions(share_id);
        """;
}
