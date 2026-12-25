using Microsoft.Data.Sqlite;

namespace ClipStudio.Cloud.Data;

public sealed class DeviceRepository
{
    private readonly CloudDb _db;

    public DeviceRepository(CloudDb db) => _db = db;

    private const string Cols = "d.id, d.name, d.platform, d.token_hash, d.token_prefix, d.created_at, d.created_by, d.last_seen_at, d.last_ip, d.revoked_at";

    private static DeviceRecord Read(SqliteDataReader r, bool withCounts = false)
    {
        static string? S(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? null : rd.GetString(i);
        var d = new DeviceRecord
        {
            Id = r.GetString(0),
            Name = r.GetString(1),
            Platform = S(r, 2),
            TokenHash = r.GetString(3),
            TokenPrefix = r.GetString(4),
            CreatedAt = S(r, 5),
            CreatedBy = S(r, 6),
            LastSeenAt = S(r, 7),
            LastIp = S(r, 8),
            RevokedAt = S(r, 9)
        };
        if (withCounts)
        {
            d.Uploads = r.IsDBNull(10) ? 0 : r.GetInt32(10);
            d.ClipCount = r.IsDBNull(11) ? 0 : r.GetInt32(11);
        }
        return d;
    }

    public List<DeviceRecord> List()
    {
        var list = new List<DeviceRecord>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {Cols},
              (SELECT COUNT(*) FROM clips c WHERE c.device_id = d.id) AS uploads,
              (SELECT COUNT(*) FROM clips c WHERE c.device_id = d.id AND c.deleted_at IS NULL) AS clip_count
            FROM devices d ORDER BY d.created_at DESC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r, true));
        return list;
    }

    public DeviceRecord? Get(string id)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Cols} FROM devices d WHERE d.id=@id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public DeviceRecord? GetByTokenHash(string tokenHash)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Cols} FROM devices d WHERE d.token_hash=@h;";
        cmd.Parameters.AddWithValue("@h", tokenHash);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public void Insert(DeviceRecord d)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO devices(id,name,platform,token_hash,token_prefix,created_at,created_by) VALUES(@id,@n,@p,@h,@pre,@c,@by);";
        cmd.Parameters.AddWithValue("@id", d.Id);
        cmd.Parameters.AddWithValue("@n", d.Name);
        cmd.Parameters.AddWithValue("@p", (object?)d.Platform ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@h", d.TokenHash);
        cmd.Parameters.AddWithValue("@pre", d.TokenPrefix);
        cmd.Parameters.AddWithValue("@c", d.CreatedAt ?? CloudTime.NowIso());
        cmd.Parameters.AddWithValue("@by", (object?)d.CreatedBy ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void Rename(string id, string name)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE devices SET name=@n WHERE id=@id;";
        cmd.Parameters.AddWithValue("@n", name);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void Revoke(string id, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE devices SET revoked_at=@now WHERE id=@id AND revoked_at IS NULL;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void Touch(string id, string now, string? ip)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE devices SET last_seen_at=@now, last_ip=@ip WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@ip", (object?)ip ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }
}
