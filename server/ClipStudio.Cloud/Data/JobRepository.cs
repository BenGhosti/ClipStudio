using Microsoft.Data.Sqlite;

namespace ClipStudio.Cloud.Data;

/// <summary>Restart-safe SQLite job queue (thumbnail / proxy / retag).</summary>
public sealed class JobRepository
{
    private readonly CloudDb _db;

    public JobRepository(CloudDb db) => _db = db;

    public long Enqueue(string kind, string? clipId, string? payload, string? now = null)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO jobs(kind,clip_id,payload,state,attempts,created_at) VALUES(@k,@c,@p,'queued',0,@now); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("@k", kind);
        cmd.Parameters.AddWithValue("@c", (object?)clipId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@p", (object?)payload ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@now", now ?? CloudTime.NowIso());
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public bool HasActiveJob(string kind, string clipId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM jobs WHERE kind=@k AND clip_id=@c AND state IN ('queued','running') LIMIT 1;";
        cmd.Parameters.AddWithValue("@k", kind);
        cmd.Parameters.AddWithValue("@c", clipId);
        return cmd.ExecuteScalar() != null;
    }

    public void ResetRunningToQueued()
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state='queued', run_after=NULL WHERE state='running';";
        cmd.ExecuteNonQuery();
    }

    public JobRecord? Dequeue(string now)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        long id; string kind; string? clipId; string? payload; int attempts;
        using (var sel = conn.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT id, kind, clip_id, payload, attempts FROM jobs WHERE state='queued' AND (run_after IS NULL OR run_after <= @now) ORDER BY id LIMIT 1;";
            sel.Parameters.AddWithValue("@now", now);
            using var r = sel.ExecuteReader();
            if (!r.Read()) { tx.Commit(); return null; }
            id = r.GetInt64(0);
            kind = r.GetString(1);
            clipId = r.IsDBNull(2) ? null : r.GetString(2);
            payload = r.IsDBNull(3) ? null : r.GetString(3);
            attempts = r.GetInt32(4) + 1;
        }
        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE jobs SET state='running', started_at=@now, attempts=@a, error=NULL, run_after=NULL WHERE id=@id;";
            upd.Parameters.AddWithValue("@now", now);
            upd.Parameters.AddWithValue("@a", attempts);
            upd.Parameters.AddWithValue("@id", id);
            upd.ExecuteNonQuery();
        }
        tx.Commit();
        return new JobRecord { Id = id, Kind = kind, ClipId = clipId, Payload = payload, Attempts = attempts };
    }

    public void Complete(long id, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state='done', finished_at=@now, error=NULL WHERE id=@id;";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Marks a job failed; retries up to 3 attempts with a short backoff, then gives up.</summary>
    public void Fail(long id, int attempts, string error, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        if (attempts >= 3)
        {
            cmd.CommandText = "UPDATE jobs SET state='failed', finished_at=@now, error=@e WHERE id=@id;";
        }
        else
        {
            cmd.CommandText = "UPDATE jobs SET state='queued', run_after=@after, error=@e WHERE id=@id;";
            cmd.Parameters.AddWithValue("@after", CloudTime.ToIso(DateTimeOffset.UtcNow.AddSeconds(attempts * 5)));
        }
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@e", error.Length > 500 ? error[..500] : error);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void Requeue(long id)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state='queued', run_after=NULL WHERE id=@id AND state='running';";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void CancelForClip(string clipId, string now)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state='cancelled', finished_at=@now WHERE clip_id=@clip AND state='queued';";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@clip", clipId);
        cmd.ExecuteNonQuery();
    }

    public int DeleteOldFinished(string cutoffIso)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM jobs WHERE state IN ('done','failed','cancelled') AND finished_at IS NOT NULL AND finished_at < @cut;";
        cmd.Parameters.AddWithValue("@cut", cutoffIso);
        return cmd.ExecuteNonQuery();
    }

    public List<string> ListPendingRetagClips()
    {
        var list = new List<string>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id FROM clips c
            WHERE c.pending_retag=1 AND c.deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.clip_id=c.id AND j.kind='retag' AND j.state IN ('queued','running'));
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }
}
