namespace ClipStudio.Cloud.Auth;

/// <summary>In-memory rate limiter for login and PIN attempts (per key, e.g. client IP).</summary>
public sealed class AttemptLimiter
{
    private sealed class Entry
    {
        public readonly List<DateTime> Failures = new();
        public DateTime LockedUntil;
        public int Strikes;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private DateTime _lastPrune = DateTime.UtcNow;
    private const int MaxEntries = 20000;

    public bool IsLocked(string key, out TimeSpan retryAfter)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            PruneLocked(now);
            if (_entries.TryGetValue(key, out var e) && e.LockedUntil > now)
            {
                retryAfter = e.LockedUntil - now;
                return true;
            }
            retryAfter = TimeSpan.Zero;
            return false;
        }
    }

    /// <summary>Records a failed attempt. Returns true if the key is now locked.</summary>
    public bool Fail(string key, int maxAttempts, TimeSpan window, TimeSpan baseLockout)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            PruneLocked(now);
            if (!_entries.TryGetValue(key, out var e))
            {
                // Hard memory cap: fail closed instead of silently dropping new keys, otherwise an attacker who fills
                // the table with arbitrary keys would disable rate limiting for every further key.
                if (_entries.Count >= MaxEntries) return true;
                e = new Entry();
                _entries[key] = e;
            }
            if (e.LockedUntil > now) return true;
            e.Failures.RemoveAll(t => now - t > window);
            e.Failures.Add(now);
            if (e.Failures.Count >= maxAttempts)
            {
                double factor = Math.Pow(2, Math.Min(e.Strikes, 4));
                double seconds = Math.Min(baseLockout.TotalSeconds * factor, 900);
                e.LockedUntil = now.AddSeconds(seconds);
                e.Strikes++;
                e.Failures.Clear();
                return true;
            }
            return false;
        }
    }

    public void Reset(string key)
    {
        lock (_gate) _entries.Remove(key);
    }

    /// <summary>Housekeeping: remove stale entries to keep memory bounded.</summary>
    public void Prune()
    {
        lock (_gate) PruneLocked(DateTime.UtcNow, force: true);
    }

    private void PruneLocked(DateTime now, bool force = false)
    {
        if (!force && (now - _lastPrune).TotalSeconds < 30) return;
        _lastPrune = now;
        var stale = _entries.Where(kv => kv.Value.LockedUntil < now && kv.Value.Failures.All(t => now - t > TimeSpan.FromHours(1)))
            .Select(kv => kv.Key).ToList();
        foreach (var k in stale) _entries.Remove(k);
    }
}
