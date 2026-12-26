using System.Buffers;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ClipStudio.Core;

/// <summary>
/// Reads custom clip names from Medal's library database (Medal v4+: %APPDATA%\Medal\medal-*.db, table "contents",
/// column "metadata"). Older Medal versions stored names in store\clips.json (handled by the scanner).
/// </summary>
public static class MedalLibraryDb
{
    public static Dictionary<string, string> LoadTitles(string medalRoot, List<string>? warnings = null)
    {
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dbFiles = new List<string>();
        void AddDir(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.EnumerateFiles(dir, "medal-*.db"))
                {
                    if (f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)) continue;
                    dbFiles.Add(f);
                }
            }
            catch { /* ignore unreadable folders */ }
        }

        // Library-local copy first (e.g. <MedalRoot>\Databases), then the live app database (newer wins).
        AddDir(Path.Combine(medalRoot, "Databases"));
        AddDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Medal"));

        foreach (var db in dbFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string cs = new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 2 }.ToString();
                using var conn = new SqliteConnection(cs);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT video_path, metadata FROM contents WHERE video_path IS NOT NULL AND metadata IS NOT NULL;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string videoPath = r.IsDBNull(0) ? string.Empty : r.GetString(0);
                    if (string.IsNullOrWhiteSpace(videoPath)) continue;
                    byte[]? blob = r.IsDBNull(1) ? null : r.GetValue(1) as byte[];
                    string title = MedalMetadataDecoder.ExtractTitle(blob);
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    string fileName = Path.GetFileName(videoPath);
                    if (fileName.Length > 0) titles[fileName] = title.Trim();
                }
            }
            catch (Exception ex)
            {
                Log.Info($"Medal library database could not be read ({Path.GetFileName(db)}): {ex.Message}");
            }
        }
        return titles;
    }
}

/// <summary>
/// Decoder for Medal's compact tagged metadata blob (contents.metadata). Top-level fields are encoded with a
/// one-byte tag: high nibble = string length (12 = extended length in the next byte), low nibble = type
/// (7 = UTF-8 text, 5 = numeric text). The clip name is the first field: key tag 0x57 + "title".
/// </summary>
public static class MedalMetadataDecoder
{
    private static readonly byte[] TitleKey = [(byte)'t', (byte)'i', (byte)'t', (byte)'l', (byte)'e'];

    public static string ExtractTitle(byte[]? blob)
    {
        if (blob == null || blob.Length < TitleKey.Length + 2) return string.Empty;
        int search = 0;
        while (search < blob.Length)
        {
            int idx = IndexOf(blob, TitleKey, search);
            if (idx < 0) return string.Empty;
            search = idx + 1;
            // The key must be encoded as 0x57 (length 5, type 7 = string) directly before "title".
            if (idx == 0 || blob[idx - 1] != 0x57) continue;
            int p = idx + TitleKey.Length;
            string? value = TryReadValue(blob, p);
            if (value != null) return value.Trim();
        }
        return string.Empty;
    }

    private static string? TryReadValue(byte[] blob, int pos)
    {
        if (pos >= blob.Length) return null;
        byte tag = blob[pos];
        int type = tag & 0x0F;
        int len = tag >> 4;
        int start = pos + 1;
        if (len == 0x0C)
        {
            // Extended length: one length byte follows the tag.
            if (start >= blob.Length) return null;
            len = blob[start];
            start++;
        }
        if (type != 7 && type != 5) return null;
        if (len == 0) return string.Empty;
        if (start >= blob.Length) return null;
        // Be liberal: a length byte can be stale/cut off for very long emoji-heavy names. Decode only the available
        // bytes and stop at the first malformed/incomplete UTF-8 sequence or control character instead of failing.
        int available = Math.Min(len, blob.Length - start);
        return DecodeTitle(blob.AsSpan(start, available));
    }

    private static string? DecodeTitle(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder(data.Length);
        int i = 0;
        while (i < data.Length)
        {
            var status = Rune.DecodeFromUtf8(data[i..], out Rune rune, out int consumed);
            if (status != OperationStatus.Done) break; // incomplete / invalid byte sequence = end of text
            i += consumed;
            if (rune.Value == 0xFEFF) continue; // BOM
            if (Rune.IsControl(rune) || rune.Value == 0xFFFD) break; // binary data that follows the title
            sb.Append(rune.ToString());
        }
        string text = sb.ToString().Trim();
        return text.Length > 0 ? text : null;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start)
    {
        int limit = haystack.Length - needle.Length;
        for (int i = Math.Max(0, start); i <= limit; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        return -1;
    }
}
