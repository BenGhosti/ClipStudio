using Microsoft.Data.Sqlite;

namespace ClipStudio.Cloud.Data;

public sealed class UserRepository
{
    private readonly CloudDb _db;

    public UserRepository(CloudDb db) => _db = db;

    public UserRecord? FindByUsername(string username)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, username, password_hash, role FROM users WHERE username=@u COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("@u", username);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new UserRecord { Id = r.GetInt64(0), Username = r.GetString(1), PasswordHash = r.GetString(2), Role = r.GetString(3) };
    }

    public void UpdateLastLogin(long userId, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET last_login_at=@now WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }

    public void UpdatePassword(long userId, string passwordHash)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET password_hash=@p WHERE id=@id;";
        cmd.Parameters.AddWithValue("@p", passwordHash);
        cmd.Parameters.AddWithValue("@id", userId);
        cmd.ExecuteNonQuery();
    }
}

public sealed class SessionRepository
{
    private readonly CloudDb _db;

    public SessionRepository(CloudDb db) => _db = db;

    public void Create(string id, long userId, string tokenHash, string csrfToken, string createdAt, string expiresAt, string ip, string? userAgent)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sessions(id,user_id,token_hash,csrf_token,created_at,expires_at,last_seen_at,ip,user_agent)
            VALUES(@id,@uid,@th,@csrf,@c,@e,@c,@ip,@ua);
            """;
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@uid", userId);
        cmd.Parameters.AddWithValue("@th", tokenHash);
        cmd.Parameters.AddWithValue("@csrf", csrfToken);
        cmd.Parameters.AddWithValue("@c", createdAt);
        cmd.Parameters.AddWithValue("@e", expiresAt);
        cmd.Parameters.AddWithValue("@ip", ip);
        cmd.Parameters.AddWithValue("@ua", (object?)userAgent ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public SessionUser? GetByTokenHash(string tokenHash, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.id, s.user_id, u.username, u.role, s.csrf_token, s.expires_at
            FROM sessions s JOIN users u ON u.id = s.user_id
            WHERE s.token_hash=@h AND s.expires_at > @now;
            """;
        cmd.Parameters.AddWithValue("@h", tokenHash);
        cmd.Parameters.AddWithValue("@now", now);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new SessionUser
        {
            SessionId = r.GetString(0),
            UserId = r.GetInt64(1),
            Username = r.GetString(2),
            Role = r.GetString(3),
            CsrfToken = r.GetString(4),
            ExpiresAt = r.GetString(5)
        };
    }

    public void Touch(string sessionId, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE sessions SET last_seen_at=@now WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.ExecuteNonQuery();
    }

    public void Delete(string sessionId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sessions WHERE id=@id;";
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteAllExcept(string? keepSessionId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = keepSessionId == null ? "DELETE FROM sessions;" : "DELETE FROM sessions WHERE id<>@keep;";
        if (keepSessionId != null) cmd.Parameters.AddWithValue("@keep", keepSessionId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteExpired(string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sessions WHERE expires_at <= @now;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
    }
}
