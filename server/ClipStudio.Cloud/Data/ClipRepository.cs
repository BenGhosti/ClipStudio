using Microsoft.Data.Sqlite;

namespace ClipStudio.Cloud.Data;

/// <summary>Clip metadata, thumbnails and browser-proxy cache state.</summary>
public sealed class ClipRepository
{
    private readonly CloudDb _db;

    public ClipRepository(CloudDb db) => _db = db;

    private const string ClipCols = """
        c.id, c.title, c.recorded_utc, c.recorded_offset_min, c.duration, c.mode, c.source, c.monitors,
        c.video_tracks, c.audio_tracks, c.video_titles, c.audio_titles, c.video_codec, c.audio_codec, c.encoder,
        c.width, c.height, c.fps, c.bitrate, c.size_bytes, c.sha256, c.device_id, c.device_name,
        c.original_file_name, c.medal_source_id, c.tags_json, c.uploaded_at, c.updated_at, c.version,
        c.pending_retag, c.deleted_at, c.purged_at, c.trash_path,
        (SELECT p.state FROM proxies p WHERE p.clip_id = c.id ORDER BY p.last_access_at DESC LIMIT 1) AS proxy_state,
        (SELECT p.progress FROM proxies p WHERE p.clip_id = c.id ORDER BY p.last_access_at DESC LIMIT 1) AS proxy_progress,
        (SELECT CASE WHEN t.file_name IS NOT NULL THEN 1 ELSE 0 END FROM thumbs t WHERE t.clip_id = c.id LIMIT 1) AS has_thumb
        """;

    private static ClipRecord ReadClip(SqliteDataReader r)
    {
        static string? S(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? null : rd.GetString(i);
        static int? I(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? null : rd.GetInt32(i);
        static double D(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? 0 : rd.GetDouble(i);
        static long L(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? 0 : rd.GetInt64(i);
        return new ClipRecord
        {
            Id = r.GetString(0),
            Title = r.GetString(1),
            RecordedUtc = S(r, 2),
            RecordedOffsetMin = I(r, 3),
            Duration = D(r, 4),
            Mode = S(r, 5),
            Source = S(r, 6),
            Monitors = S(r, 7),
            VideoTracks = (int)L(r, 8),
            AudioTracks = (int)L(r, 9),
            VideoTitles = S(r, 10),
            AudioTitles = S(r, 11),
            VideoCodec = S(r, 12),
            AudioCodec = S(r, 13),
            Encoder = S(r, 14),
            Width = (int)L(r, 15),
            Height = (int)L(r, 16),
            Fps = D(r, 17),
            Bitrate = D(r, 18),
            SizeBytes = L(r, 19),
            Sha256 = S(r, 20) ?? string.Empty,
            DeviceId = S(r, 21),
            DeviceName = S(r, 22),
            OriginalFileName = S(r, 23),
            MedalSourceId = S(r, 24),
            TagsJson = S(r, 25) ?? "{}",
            UploadedAt = S(r, 26) ?? string.Empty,
            UpdatedAt = S(r, 27) ?? string.Empty,
            Version = (int)L(r, 28),
            PendingRetag = L(r, 29) != 0,
            DeletedAt = S(r, 30),
            PurgedAt = S(r, 31),
            TrashPath = S(r, 32),
            ProxyState = S(r, 33),
            ProxyProgress = D(r, 34),
            HasThumb = L(r, 35) != 0
        };
    }

    public ClipRecord? Get(string id)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {ClipCols} FROM clips c WHERE c.id=@id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadClip(r) : null;
    }

    public ClipPage List(string? since, string? deviceId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(since)) { where.Add("c.updated_at > @since"); cmd.Parameters.AddWithValue("@since", since); }
        if (!string.IsNullOrWhiteSpace(deviceId)) { where.Add("c.device_id = @device"); cmd.Parameters.AddWithValue("@device", deviceId); }
        cmd.CommandText = $"SELECT {ClipCols} FROM clips c" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") + " ORDER BY c.updated_at ASC, c.id ASC;";
        var page = new ClipPage { Cursor = since };
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var c = ReadClip(r);
            if (page.Cursor == null || string.CompareOrdinal(c.UpdatedAt, page.Cursor) > 0) page.Cursor = c.UpdatedAt;
            if (c.IsDeleted) page.Deleted.Add(c);
            else page.Clips.Add(c);
        }
        return page;
    }

    public int CountActive()
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM clips WHERE deleted_at IS NULL;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void Save(ClipRecord c)
    {
        using var conn = _db.Open();
        Save(conn, c);
    }

    private static void Save(SqliteConnection conn, ClipRecord c)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clips(id,title,recorded_utc,recorded_offset_min,duration,mode,source,monitors,video_tracks,audio_tracks,
                video_titles,audio_titles,video_codec,audio_codec,encoder,width,height,fps,bitrate,size_bytes,sha256,device_id,device_name,
                original_file_name,medal_source_id,tags_json,uploaded_at,updated_at,version,pending_retag,deleted_at,purged_at,trash_path)
            VALUES(@id,@title,@rec,@off,@dur,@mode,@src,@mon,@vt,@at,@vtt,@att,@vc,@ac,@enc,@w,@h,@fps,@br,@size,@sha,@dev,@devname,
                @orig,@medal,@tags,@up,@upd,@ver,@retag,@del,@purged,@trash)
            ON CONFLICT(id) DO UPDATE SET
                title=excluded.title, recorded_utc=excluded.recorded_utc, recorded_offset_min=excluded.recorded_offset_min,
                duration=excluded.duration, mode=excluded.mode, source=excluded.source, monitors=excluded.monitors,
                video_tracks=excluded.video_tracks, audio_tracks=excluded.audio_tracks, video_titles=excluded.video_titles,
                audio_titles=excluded.audio_titles, video_codec=excluded.video_codec, audio_codec=excluded.audio_codec,
                encoder=excluded.encoder, width=excluded.width, height=excluded.height, fps=excluded.fps, bitrate=excluded.bitrate,
                size_bytes=excluded.size_bytes, sha256=excluded.sha256, device_id=excluded.device_id, device_name=excluded.device_name,
                original_file_name=excluded.original_file_name, medal_source_id=excluded.medal_source_id, tags_json=excluded.tags_json,
                uploaded_at=excluded.uploaded_at, updated_at=excluded.updated_at, version=excluded.version, pending_retag=excluded.pending_retag,
                deleted_at=excluded.deleted_at, purged_at=excluded.purged_at, trash_path=excluded.trash_path;
            """;
        cmd.Parameters.AddWithValue("@id", c.Id);
        cmd.Parameters.AddWithValue("@title", c.Title);
        cmd.Parameters.AddWithValue("@rec", (object?)c.RecordedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@off", (object?)c.RecordedOffsetMin ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@dur", c.Duration);
        cmd.Parameters.AddWithValue("@mode", (object?)c.Mode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@src", (object?)c.Source ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@mon", (object?)c.Monitors ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@vt", c.VideoTracks);
        cmd.Parameters.AddWithValue("@at", c.AudioTracks);
        cmd.Parameters.AddWithValue("@vtt", (object?)c.VideoTitles ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@att", (object?)c.AudioTitles ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@vc", (object?)c.VideoCodec ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ac", (object?)c.AudioCodec ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@enc", (object?)c.Encoder ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@w", c.Width);
        cmd.Parameters.AddWithValue("@h", c.Height);
        cmd.Parameters.AddWithValue("@fps", c.Fps);
        cmd.Parameters.AddWithValue("@br", c.Bitrate);
        cmd.Parameters.AddWithValue("@size", c.SizeBytes);
        cmd.Parameters.AddWithValue("@sha", c.Sha256);
        cmd.Parameters.AddWithValue("@dev", (object?)c.DeviceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@devname", (object?)c.DeviceName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@orig", (object?)c.OriginalFileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@medal", (object?)c.MedalSourceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@tags", c.TagsJson);
        cmd.Parameters.AddWithValue("@up", c.UploadedAt);
        cmd.Parameters.AddWithValue("@upd", c.UpdatedAt);
        cmd.Parameters.AddWithValue("@ver", c.Version);
        cmd.Parameters.AddWithValue("@retag", c.PendingRetag ? 1 : 0);
        cmd.Parameters.AddWithValue("@del", (object?)c.DeletedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@purged", (object?)c.PurgedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@trash", (object?)c.TrashPath ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void UpdateTitle(string id, string title, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET title=@t, pending_retag=1, updated_at=@now WHERE id=@id;";
        cmd.Parameters.AddWithValue("@t", title);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void MarkRetagged(string id, long sizeBytes, string sha256, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET pending_retag=0, size_bytes=@size, sha256=@sha, updated_at=@now WHERE id=@id;";
        cmd.Parameters.AddWithValue("@size", sizeBytes);
        cmd.Parameters.AddWithValue("@sha", sha256);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void MarkDeleted(string id, string now, string? trashPath)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET deleted_at=@now, updated_at=@now, pending_retag=0, trash_path=@trash WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@trash", (object?)trashPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void MarkPurged(string id, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET purged_at=@now, trash_path=NULL, updated_at=@now WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void Restore(string id, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET deleted_at=NULL, purged_at=NULL, trash_path=NULL, updated_at=@now WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    // ---- thumbnails ----

    public ThumbRecord? GetThumb(string clipId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT clip_id, state, file_name, error, created_at FROM thumbs WHERE clip_id=@id;";
        cmd.Parameters.AddWithValue("@id", clipId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new ThumbRecord
        {
            ClipId = r.GetString(0),
            State = r.IsDBNull(1) ? null : r.GetString(1),
            FileName = r.IsDBNull(2) ? null : r.GetString(2),
            Error = r.IsDBNull(3) ? null : r.GetString(3),
            CreatedAt = r.IsDBNull(4) ? null : r.GetString(4)
        };
    }

    public void UpsertThumb(string clipId, string state, string? fileName, int width, int height, string? error, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO thumbs(clip_id,state,file_name,width,height,created_at,error) VALUES(@id,@s,@f,@w,@h,@t,@e)
            ON CONFLICT(clip_id) DO UPDATE SET state=excluded.state, file_name=excluded.file_name, width=excluded.width,
                height=excluded.height, created_at=excluded.created_at, error=excluded.error;
            """;
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@s", state);
        cmd.Parameters.AddWithValue("@f", (object?)fileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@w", width);
        cmd.Parameters.AddWithValue("@h", height);
        cmd.Parameters.AddWithValue("@t", now);
        cmd.Parameters.AddWithValue("@e", (object?)error ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void DeleteThumbRow(string clipId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM thumbs WHERE clip_id=@id;";
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteAllThumbRows()
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM thumbs;";
        cmd.ExecuteNonQuery();
    }

    // ---- browser proxies ----

    private static ProxyRecord ReadProxy(SqliteDataReader r) => new()
    {
        ClipId = r.GetString(0),
        VideoTrack = r.GetInt32(1),
        AudioTrack = r.GetInt32(2),
        State = r.IsDBNull(3) ? "queued" : r.GetString(3),
        Progress = r.IsDBNull(4) ? 0 : r.GetDouble(4),
        FileName = r.IsDBNull(5) ? null : r.GetString(5),
        Codec = r.IsDBNull(6) ? null : r.GetString(6),
        Encoder = r.IsDBNull(7) ? null : r.GetString(7),
        SizeBytes = r.IsDBNull(8) ? 0 : r.GetInt64(8),
        CreatedAt = r.IsDBNull(9) ? null : r.GetString(9),
        LastAccessAt = r.IsDBNull(10) ? null : r.GetString(10),
        Error = r.IsDBNull(11) ? null : r.GetString(11)
    };

    private const string ProxyCols = "clip_id, video_track, audio_track, state, progress, file_name, codec, encoder, size_bytes, created_at, last_access_at, error";

    public ProxyRecord? GetProxy(string clipId, int vt, int at)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {ProxyCols} FROM proxies WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadProxy(r) : null;
    }

    public List<ProxyRecord> ListAllProxies()
    {
        var list = new List<ProxyRecord>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {ProxyCols} FROM proxies ORDER BY last_access_at ASC;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadProxy(r));
        return list;
    }

    public void QueueProxy(string clipId, int vt, int at, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO proxies(clip_id,video_track,audio_track,state,progress,created_at,last_access_at)
            VALUES(@id,@vt,@at,'queued',0,@now,@now)
            ON CONFLICT(clip_id,video_track,audio_track) DO UPDATE SET
                state='queued', progress=0, error=NULL, file_name=NULL, codec=NULL, encoder=NULL, size_bytes=NULL,
                created_at=@now, last_access_at=@now;
            """;
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
    }

    public void SetProxyRunning(string clipId, int vt, int at, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE proxies SET state='running', progress=0, error=NULL, created_at=@now, last_access_at=@now WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
    }

    public void SetProxyProgress(string clipId, int vt, int at, double progress)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE proxies SET progress=@p WHERE clip_id=@id AND video_track=@vt AND audio_track=@at AND state='running';";
        cmd.Parameters.AddWithValue("@p", Math.Clamp(progress, 0, 100));
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.ExecuteNonQuery();
    }

    public void CompleteProxy(string clipId, int vt, int at, string fileName, string codec, string encoder, long sizeBytes, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE proxies SET state='ready', progress=100, file_name=@f, codec=@c, encoder=@e, size_bytes=@s, error=NULL, last_access_at=@now WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
        cmd.Parameters.AddWithValue("@f", fileName);
        cmd.Parameters.AddWithValue("@c", codec);
        cmd.Parameters.AddWithValue("@e", encoder);
        cmd.Parameters.AddWithValue("@s", sizeBytes);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.ExecuteNonQuery();
    }

    public void FailProxy(string clipId, int vt, int at, string error)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE proxies SET state='failed', error=@e WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
        cmd.Parameters.AddWithValue("@e", error.Length > 500 ? error[..500] : error);
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.ExecuteNonQuery();
    }

    public void TouchProxy(string clipId, int vt, int at, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE proxies SET last_access_at=@now WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.ExecuteNonQuery();
    }

    public void DeleteProxy(string clipId, int vt, int at)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM proxies WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.Parameters.AddWithValue("@vt", vt);
        cmd.Parameters.AddWithValue("@at", at);
        cmd.ExecuteNonQuery();
    }

    public void DeleteProxiesForClip(string clipId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM proxies WHERE clip_id=@id;";
        cmd.Parameters.AddWithValue("@id", clipId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteAllProxyRows()
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM proxies;";
        cmd.ExecuteNonQuery();
    }
}
