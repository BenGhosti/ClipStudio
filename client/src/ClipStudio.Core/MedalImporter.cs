using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace ClipStudio.Core;

public sealed class MedalClipEntry
{
    public string SourceId { get; set; } = string.Empty; // MEDAL_SOURCE_ID
    public string SourceKind { get; set; } = "clips"; // clips | edits
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset RecordedAtUtc { get; set; }
    public int RecordedOffsetMinutes { get; set; }
    public string? MedalUuid { get; set; }
    public string? MedalClipId { get; set; }
    public bool FromMetadata { get; set; }
    public double MetaDuration { get; set; }
    public double MetaBitrateMbps { get; set; }
    public DateTimeOffset RecordedAtLocal => RecordedAtUtc.ToOffset(TimeSpan.FromMinutes(RecordedOffsetMinutes));
}

public sealed class MedalInventory
{
    public string MedalRoot { get; set; } = string.Empty;
    public string? ClipsJsonPath { get; set; }
    public bool ClipsJsonFound => !string.IsNullOrWhiteSpace(ClipsJsonPath) && File.Exists(ClipsJsonPath);
    public List<MedalClipEntry> Entries { get; set; } = [];
    public int ClipsCount { get; set; }
    public int EditsCount { get; set; }
    public long ClipsBytes { get; set; }
    public long EditsBytes { get; set; }
    public int MetadataEntries { get; set; }
    public int FileOnlyEntries { get; set; }
    public int MetadataWithoutFile { get; set; }
    /// <summary>Number of clips whose custom Medal name came from Medal's own library database (Medal v4+).</summary>
    public int LibraryDbTitles { get; set; }
    public List<string> Warnings { get; set; } = [];
}

public sealed class MedalDetection
{
    public string? MedalRoot { get; set; }
    public string? ClipsJsonPath { get; set; }
    public string? Source { get; set; }
}

public static class MedalDetector
{
    public static MedalDetection Detect(string? overrideClipsJson = null)
    {
        var result = new MedalDetection();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Medal\ClipFolders");
            if (key != null)
            {
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is string path && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    {
                        result.MedalRoot = Path.GetFullPath(path);
                        result.Source = "Registry (HKCU\\Software\\Medal\\ClipFolders)";
                        break;
                    }
                }
            }
        }
        catch (Exception ex) { Log.Warn("Medal registry could not be read", ex); }

        if (result.MedalRoot == null)
        {
            var candidates = new List<string>
            {
                AppPaths.DefaultOutputDir // nur Platzhalter, wird nicht als Medal erkannt
            };
            candidates.Clear();
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady) continue;
                    candidates.Add(Path.Combine(drive.RootDirectory.FullName, "Medal"));
                }
                catch { /* egal */ }
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Medal"));
            foreach (var c in candidates)
            {
                if (Directory.Exists(Path.Combine(c, "Clips")) || Directory.Exists(c))
                {
                    result.MedalRoot = c;
                    result.Source = "Default search";
                    break;
                }
            }
        }

        string defaultJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Medal", "store", "clips.json");
        if (!string.IsNullOrWhiteSpace(overrideClipsJson) && File.Exists(overrideClipsJson)) result.ClipsJsonPath = overrideClipsJson;
        else if (File.Exists(defaultJson)) result.ClipsJsonPath = defaultJson;
        return result;
    }
}

/// <summary>
/// Liest Medal-Bestand (nur Clips\ und/oder Edits\) + clips.json (Titel, Zeit, Medal-UUID) ein.
/// Top Clips (Kopien), editor\ (Drafts/Render) und Imported werden ignoriert.
/// </summary>
public static class MedalInventoryScanner
{
    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".mov", ".webm", ".m4v", ".ts"];
    private static readonly Regex MedalNameRegex = new(@"^MedalTV(?<name>.+?)(?<ts>\d{14,17})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static MedalInventory Scan(string medalRoot, bool includeClips, bool includeEdits, string? clipsJsonPath = null)
    {
        var inv = new MedalInventory { MedalRoot = Path.GetFullPath(medalRoot) };
        if (!Directory.Exists(inv.MedalRoot)) throw new DirectoryNotFoundException("Medal folder not found: " + medalRoot);
        string defaultJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Medal", "store", "clips.json");
        inv.ClipsJsonPath = !string.IsNullOrWhiteSpace(clipsJsonPath) && File.Exists(clipsJsonPath) ? clipsJsonPath
            : (File.Exists(defaultJson) ? defaultJson : null);

        var files = new List<(string Path, string Relative, string Kind, long Size)>();
        if (includeClips) Collect(Path.Combine(inv.MedalRoot, "Clips"), "clips", inv.MedalRoot, files);
        if (includeEdits) Collect(Path.Combine(inv.MedalRoot, "Edits"), "edits", inv.MedalRoot, files);
        var byFileName = new Dictionary<string, List<(string Path, string Relative, string Kind, long Size)>>(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, (string Path, string Relative, string Kind, long Size)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            byPath[f.Path] = f;
            if (!byFileName.TryGetValue(Path.GetFileName(f.Path), out var list)) byFileName[Path.GetFileName(f.Path)] = list = [];
            list.Add(f);
        }

        var entriesByPath = new Dictionary<string, MedalClipEntry>(StringComparer.OrdinalIgnoreCase);
        if (inv.ClipsJsonFound)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(inv.ClipsJsonPath!), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                        inv.MetadataEntries++;
                        var meta = MedalMetadata.FromJson(prop.Name, prop.Value);
                        var match = ResolveFile(meta, inv.MedalRoot, byPath, byFileName);
                        if (match.Path == null)
                        {
                            inv.MetadataWithoutFile++;
                            continue;
                        }
                        var f = match;
                        // Bevorzugt den Metadateneintrag mit clipType=clip bzw. nicht-leerem Titel nehmen.
                        if (!entriesByPath.TryGetValue(f.Path, out var existing) || Score(meta) > Score(existing))
                        {
                            var entry = new MedalClipEntry
                            {
                                FilePath = f.Path,
                                RelativePath = f.Relative,
                                FileName = Path.GetFileName(f.Path),
                                SourceKind = f.Kind,
                                SizeBytes = f.Size,
                                Title = CleanTitle(meta.Title, f.Path, f.Kind, inv.MedalRoot),
                                MedalUuid = meta.Uuid,
                                MedalClipId = meta.ClipId,
                                FromMetadata = true,
                                MetaDuration = meta.Duration,
                                MetaBitrateMbps = meta.BitrateKbps > 0 ? meta.BitrateKbps / 1000.0 : 0,
                                SourceId = !string.IsNullOrWhiteSpace(meta.Uuid) ? meta.Uuid! : FileSourceId(f.Relative, f.Size)
                            };
                            DateTimeOffset local = meta.RecordedLocal ?? FallbackRecordedLocal(f.Path, f.Kind, inv.MedalRoot, f.Relative);
                            entry.RecordedOffsetMinutes = (int)local.Offset.TotalMinutes;
                            entry.RecordedAtUtc = local.ToUniversalTime();
                            entriesByPath[f.Path] = entry;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                inv.Warnings.Add("clips.json could not be read: " + ex.Message);
                Log.Warn("Medal clips.json could not be read", ex);
            }
        }
        // Medal v4+ keeps the custom clip names in its SQLite library database (medal-*.db) instead of clips.json.
        var dbTitles = MedalLibraryDb.LoadTitles(inv.MedalRoot, inv.Warnings);
        if (!inv.ClipsJsonFound && dbTitles.Count == 0)
        {
            inv.Warnings.Add("clips.json / Medal library database not found – titles/times are derived from file names and folders.");
        }

        // Dateien ohne Metadateneintrag
        foreach (var f in files)
        {
            if (entriesByPath.ContainsKey(f.Path)) continue;
            DateTimeOffset local = FallbackRecordedLocal(f.Path, f.Kind, inv.MedalRoot, f.Relative);
            entriesByPath[f.Path] = new MedalClipEntry
            {
                FilePath = f.Path,
                RelativePath = f.Relative,
                FileName = Path.GetFileName(f.Path),
                SourceKind = f.Kind,
                SizeBytes = f.Size,
                Title = CleanTitle(null, f.Path, f.Kind, inv.MedalRoot),
                RecordedAtUtc = local.ToUniversalTime(),
                RecordedOffsetMinutes = (int)local.Offset.TotalMinutes,
                SourceId = FileSourceId(f.Relative, f.Size),
                FromMetadata = false
            };
        }

        inv.Entries = entriesByPath.Values.OrderBy(e => e.RecordedAtUtc).ToList();
        foreach (var e in inv.Entries)
        {
            if (e.SourceKind == "clips") { inv.ClipsCount++; inv.ClipsBytes += e.SizeBytes; }
            else { inv.EditsCount++; inv.EditsBytes += e.SizeBytes; }
            // Custom clip name from Medal's library database wins over game/folder/file-derived fallback titles.
            if (dbTitles.TryGetValue(e.FileName, out var dbTitle) && !string.IsNullOrWhiteSpace(dbTitle))
            {
                e.Title = CleanTitle(dbTitle, e.FilePath, e.SourceKind, inv.MedalRoot);
                e.FromMetadata = true;
                inv.LibraryDbTitles++;
            }
        }
        inv.FileOnlyEntries = inv.Entries.Count(e => !e.FromMetadata);
        return inv;
    }

    // Kept for compatibility with older call sites/tests.
    private static void Collect(string folder, string kind, string root, List<(string, string, string, long)> list)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                if (!VideoExtensions.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
                var fi = new FileInfo(file);
                if (fi.Length <= 0) continue;
                string rel = Path.GetRelativePath(root, file);
                list.Add((fi.FullName, rel, kind, fi.Length));
            }
            catch { /* egal */ }
        }
    }

    private static (string? Path, string Relative, string Kind, long Size) ResolveFile(MedalMeta meta, string root,
        Dictionary<string, (string Path, string Relative, string Kind, long Size)> byPath,
        Dictionary<string, List<(string Path, string Relative, string Kind, long Size)>> byFileName)
    {
        foreach (var p in new[] { meta.FilePath, meta.OriginalFilePath })
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string full = p;
            try { if (!Path.IsPathRooted(full)) full = Path.Combine(root, full); full = Path.GetFullPath(full); } catch { continue; }
            if (byPath.TryGetValue(full, out var hit)) return (hit.Path, hit.Relative, hit.Kind, hit.Size);
            string fn = Path.GetFileName(p);
            if (!string.IsNullOrWhiteSpace(fn) && byFileName.TryGetValue(fn, out var cands) && cands.Count > 0)
            {
                // Bevorzugt gleicher Unterordner/Kategorie
                var c = cands[0];
                return (c.Path, c.Relative, c.Kind, c.Size);
            }
        }
        return (null, "", "", 0);
    }

    private static int Score(MedalMeta m) => (string.IsNullOrWhiteSpace(m.Title) ? 0 : 5) + (m.ClipType == "clip" ? 3 : 0) + (m.Duration > 0 ? 1 : 0);
    private static int Score(MedalClipEntry e) => (string.IsNullOrWhiteSpace(e.Title) ? 0 : 5) + 3 + (e.MetaDuration > 0 ? 1 : 0);

    private static string CleanTitle(string? title, string filePath, string kind, string medalRoot)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            string t = ClipNaming.TruncateTitle(title.Trim(), 100).Trim();
            return t.Length > 0 ? t : "Medal Clip";
        }
        string? category = null;
        try
        {
            if (kind == "clips")
            {
                string rel = Path.GetRelativePath(Path.Combine(medalRoot, "Clips"), filePath);
                var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Length > 1) category = parts[0];
            }
        }
        catch { /* egal */ }
        string baseName = Path.GetFileNameWithoutExtension(filePath);
        var m = MedalNameRegex.Match(baseName);
        if (!string.IsNullOrWhiteSpace(category)) return category!;
        if (m.Success)
        {
            string raw = m.Groups["name"].Value;
            // KamelSchreibweise/Unterstriche etwas lesbarer machen
            raw = Regex.Replace(raw, "(?<=[a-z0-9])(?=[A-Z])", " ").Replace('_', ' ').Trim();
            if (raw.StartsWith("Screen Recording", StringComparison.OrdinalIgnoreCase)) raw = "Screen Recording";
            if (!string.IsNullOrWhiteSpace(raw)) return raw;
        }
        return baseName.Length > 0 ? baseName : "Medal Clip";
    }

    private static DateTimeOffset FallbackRecordedLocal(string filePath, string kind, string medalRoot, string relative)
    {
        var m = MedalNameRegex.Match(Path.GetFileNameWithoutExtension(filePath));
        if (m.Success)
        {
            string ts = m.Groups["ts"].Value;
            string fmt = ts.Length >= 17 ? "yyyyMMddHHmmssfff" : (ts.Length >= 14 ? "yyyyMMddHHmmss" : "");
            if (fmt.Length > 0 && DateTime.TryParseExact(ts[..Math.Min(ts.Length, fmt.Length)], fmt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var local))
                return new DateTimeOffset(local);
        }
        try
        {
            var fi = new FileInfo(filePath);
            return new DateTimeOffset(fi.LastWriteTime);
        }
        catch
        {
            return DateTimeOffset.Now;
        }
    }

    internal static string FileSourceId(string relativePath, long size)
    {
        using var sha = SHA1.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(relativePath.Replace('\\', '/').ToLowerInvariant() + "|" + size));
        return "medal-file-" + Convert.ToHexString(hash, 0, 10).ToLowerInvariant();
    }

    internal sealed class MedalMeta
    {
        public string Uuid = "";
        public string? Title;
        public string? ClipId;
        public string? FilePath;
        public string? OriginalFilePath;
        public string? ClipType;
        public double Duration;
        public int BitrateKbps;
        public DateTimeOffset? RecordedLocal;
    }

    private static class MedalMetadata
    {
        public static MedalMeta FromJson(string uuid, JsonElement e)
        {
            var m = new MedalMeta { Uuid = uuid };
            m.Title = GetString(e, "GameTitle");
            if (string.IsNullOrWhiteSpace(m.Title) && e.TryGetProperty("Content", out var content) && content.ValueKind == JsonValueKind.Object)
                m.Title = GetString(content, "contentTitle");
            m.ClipId = GetString(e, "clipID");
            m.FilePath = GetString(e, "FilePath");
            m.OriginalFilePath = GetString(e, "originalFilePath");
            m.ClipType = GetString(e, "clipType");
            double dur = GetNumber(e, "duration");
            if (dur <= 0 && e.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                if (meta.TryGetProperty("duration", out var md))
                {
                    if (md.ValueKind == JsonValueKind.Number) dur = md.GetDouble();
                    else if (md.ValueKind == JsonValueKind.String && TimeSpan.TryParse(md.GetString(), CultureInfo.InvariantCulture, out var ts)) dur = ts.TotalSeconds;
                }
                double br = GetNumber(meta, "bitrate");
                if (br > 0) m.BitrateKbps = (int)br;
            }
            m.Duration = dur;
            double tc = GetNumber(e, "TimeCreated");
            if (tc <= 0) tc = GetNumber(e, "Content.created") / 1000.0;
            if (tc > 0)
            {
                try
                {
                    var utc = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(tc * 1000.0));
                    m.RecordedLocal = TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.Local);
                }
                catch { /* egal */ }
            }
            return m;
        }

        private static string? GetString(JsonElement e, string path)
        {
            var cur = e;
            foreach (var part in path.Split('.'))
            {
                if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(part, out cur)) return null;
            }
            return cur.ValueKind == JsonValueKind.String ? cur.GetString() : null;
        }

        private static double GetNumber(JsonElement e, string path)
        {
            var cur = e;
            foreach (var part in path.Split('.'))
            {
                if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(part, out cur)) return 0;
            }
            if (cur.ValueKind == JsonValueKind.Number) return cur.GetDouble();
            if (cur.ValueKind == JsonValueKind.String && double.TryParse(cur.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v)) return v;
            return 0;
        }
    }
}
