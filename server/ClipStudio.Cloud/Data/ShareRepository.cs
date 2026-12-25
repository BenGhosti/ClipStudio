using Microsoft.Data.Sqlite;

namespace ClipStudio.Cloud.Data;

public sealed class ShareRepository
{
    private readonly CloudDb _db;

    public ShareRepository(CloudDb db) => _db = db;

    private const string Cols = "id, clip_id, token_hash, token_prefix, token_cipher, created_at, created_by, expires_at, pin_hash, revoked_at, view_count, last_view_at";

    private static ShareRecord Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        ClipId = r.GetString(1),
        TokenHash = r.GetString(2),
        TokenPrefix = r.GetString(3),
        TokenCipher = r.IsDBNull(4) ? null : r.GetString(4),
        CreatedAt = r.IsDBNull(5) ? null : r.GetString(5),
        CreatedBy = r.IsDBNull(6) ? null : r.GetString(6),
        ExpiresAt = r.IsDBNull(7) ? null : r.GetString(7),
        PinHash = r.IsDBNull(8) ? null : r.GetString(8),
        RevokedAt = r.IsDBNull(9) ? null : r.GetString(9),
        ViewCount = r.IsDBNull(10) ? 0 : r.GetInt32(10),
        LastViewAt = r.IsDBNull(11) ? null : r.GetString(11)
    };

    public void Insert(ShareRecord s)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO share_links(id,clip_id,token_hash,token_prefix,token_cipher,created_at,created_by,expires_at,pin_hash,revoked_at,view_count,last_view_at)
            VALUES(@id,@clip,@hash,@pre,@cipher,@c,@by,@exp,@pin,NULL,0,NULL);
            """;
        cmd.Parameters.AddWithValue("@id", s.Id);
        cmd.Parameters.AddWithValue("@clip", s.ClipId);
        cmd.Parameters.AddWithValue("@hash", s.TokenHash);
        cmd.Parameters.AddWithValue("@pre", s.TokenPrefix);
        cmd.Parameters.AddWithValue("@cipher", (object?)s.TokenCipher ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@c", s.CreatedAt ?? CloudTime.NowIso());
        cmd.Parameters.AddWithValue("@by", (object?)s.CreatedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@exp", (object?)s.ExpiresAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@pin", (object?)s.PinHash ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public List<ShareRecord> ListByClip(string clipId)
    {
        var list = new List<ShareRecord>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Cols} FROM share_links WHERE clip_id=@id ORDER BY created_at DESC;";
        cmd.Parameters.AddWithValue("@id", clipId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public ShareRecord? GetById(string id)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Cols} FROM share_links WHERE id=@id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public ShareRecord? GetByTokenHash(string tokenHash)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Cols} FROM share_links WHERE token_hash=@h;";
        cmd.Parameters.AddWithValue("@h", tokenHash);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public void Revoke(string id, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE share_links SET revoked_at=@now WHERE id=@id AND revoked_at IS NULL;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void RevokeAllForClip(string clipId, string now)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE share_links SET revoked_at=@now WHERE clip_id=@clip AND revoked_at IS NULL;";
            cmd.Parameters.AddWithValue("@now", now);
            cmd.Parameters.AddWithValue("@clip", clipId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM share_sessions WHERE share_id IN (SELECT id FROM share_links WHERE clip_id=@clip);";
            cmd.Parameters.AddWithValue("@clip", clipId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void IncrementView(string shareId, string now, string ipHash, string? userAgent)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE share_links SET view_count = view_count + 1, last_view_at=@now WHERE id=@id;";
            cmd.Parameters.AddWithValue("@now", now);
            cmd.Parameters.AddWithValue("@id", shareId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO share_views(share_id, at, ip_hash, user_agent) VALUES(@id,@at,@ip,@ua);";
            cmd.Parameters.AddWithValue("@id", shareId);
            cmd.Parameters.AddWithValue("@at", now);
            cmd.Parameters.AddWithValue("@ip", ipHash);
            cmd.Parameters.AddWithValue("@ua", (object?)userAgent ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void CreateShareSession(string id, string shareId, string tokenHash, string now, string expiresAt)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO share_sessions(id,share_id,token_hash,created_at,expires_at) VALUES(@id,@s,@h,@c,@e);";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@s", shareId);
        cmd.Parameters.AddWithValue("@h", tokenHash);
        cmd.Parameters.AddWithValue("@c", now);
        cmd.Parameters.AddWithValue("@e", expiresAt);
        cmd.ExecuteNonQuery();
    }

    public bool IsShareUnlocked(string shareId, string tokenHash, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM share_sessions WHERE share_id=@s AND token_hash=@h AND expires_at > @now LIMIT 1;";
        cmd.Parameters.AddWithValue("@s", shareId);
        cmd.Parameters.AddWithValue("@h", tokenHash);
        cmd.Parameters.AddWithValue("@now", now);
        return cmd.ExecuteScalar() != null;
    }

    public void DeleteShareSessions(string shareId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM share_sessions WHERE share_id=@s;";
        cmd.Parameters.AddWithValue("@s", shareId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteExpiredShareSessions(string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM share_sessions WHERE expires_at <= @now;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
    }

    public int DeleteOldShares(string cutoffIso)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var ids = new List<string>();
        using (var sel = conn.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT id FROM share_links WHERE (revoked_at IS NOT NULL AND revoked_at < @cut) OR (expires_at IS NOT NULL AND expires_at < @cut);";
            sel.Parameters.AddWithValue("@cut", cutoffIso);
            using var r = sel.ExecuteReader();
            while (r.Read()) ids.Add(r.GetString(0));
        }
        foreach (var id in ids)
        {
            foreach (var sql in new[] { "DELETE FROM share_sessions WHERE share_id=@id;", "DELETE FROM share_views WHERE share_id=@id;", "DELETE FROM share_links WHERE id=@id;" })
            {
                using var d = conn.CreateCommand();
                d.Transaction = tx;
                d.CommandText = sql;
                d.Parameters.AddWithValue("@id", id);
                d.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return ids.Count;
    }
}
