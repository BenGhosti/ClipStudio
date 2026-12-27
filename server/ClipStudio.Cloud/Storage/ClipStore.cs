using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ClipStudio.Cloud.Storage;

/// <summary>Filesystem layout of the two media: clips (HDD array) and appdata (fast app cache/db).</summary>
public sealed class ClipStore
{
    private static readonly Regex ClipIdRegex = new("^[0-9a-fA-F]{32}$", RegexOptions.Compiled);
    private static readonly Regex SafeIdRegex = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    public string ClipsRoot { get; }
    public string AppRoot { get; }
    public string TrashRoot { get; }
    public string ThumbsDir { get; }
    public string ProxiesDir { get; }
    public string TmpDir { get; }
    public string LogsDir { get; }
    public string BrandingDir { get; }
    public string DbDir { get; }

    public ClipStore(CloudOptions options)
    {
        ClipsRoot = Path.GetFullPath(options.DataClips);
        AppRoot = Path.GetFullPath(options.DataApp);
        TrashRoot = Path.Combine(ClipsRoot, ".trash");
        ThumbsDir = Path.Combine(AppRoot, "thumbs");
        ProxiesDir = Path.Combine(AppRoot, "proxies");
        TmpDir = Path.Combine(AppRoot, "tmp");
        LogsDir = Path.Combine(AppRoot, "logs");
        BrandingDir = Path.Combine(AppRoot, "branding");
        DbDir = Path.Combine(AppRoot, "db");
        foreach (var dir in new[] { ClipsRoot, TrashRoot, AppRoot, ThumbsDir, ProxiesDir, TmpDir, LogsDir, BrandingDir, DbDir })
            Directory.CreateDirectory(dir);
    }

    public static bool TryNormalizeClipId(string? raw, out string id)
    {
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw.Trim();
        if (!ClipIdRegex.IsMatch(trimmed)) return false;
        id = trimmed.ToLowerInvariant();
        return true;
    }

    public static bool IsSafeId(string? id) => !string.IsNullOrEmpty(id) && SafeIdRegex.IsMatch(id) && id != "." && id != "..";

    public string ClipDir(string id) => Path.Combine(ClipsRoot, id);
    public string ClipPath(string id) => Path.Combine(ClipsRoot, id, id + ".mkv");
    public string TrashDir(string id) => Path.Combine(TrashRoot, id);
    public string ThumbPath(string id, int version) => Path.Combine(ThumbsDir, $"{id}_{version}.jpg");
    public string ProxyPath(string id, int vt, int at, int version) => Path.Combine(ProxiesDir, $"{id}_v{vt}_a{at}_{version}.mp4");
    public string NewTmpPath() => Path.Combine(TmpDir, Guid.NewGuid().ToString("N") + ".part");

    public static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    public static void TryDeleteDir(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>Copies the upload temp file to the HDD clip folder (staging + atomic rename) and removes the temp file.</summary>
    public async Task CommitFileAsync(string tempPath, string destinationPath, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        // Unique staging file per commit: two concurrent uploads of the same clip must never share a temp file.
        string staging = destinationPath + "." + Guid.NewGuid().ToString("N") + ".uploading";
        try
        {
            await using (var src = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var dst = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await src.CopyToAsync(dst, 1 << 20, ct).ConfigureAwait(false);
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(staging, destinationPath, overwrite: true);
            TryDeleteFile(tempPath);
        }
        catch
        {
            TryDeleteFile(staging);
            throw;
        }
    }

    public static void MoveDirectory(string sourceDir, string destinationDir)
    {
        if (!Directory.Exists(sourceDir)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationDir)!);
        if (Directory.Exists(destinationDir)) Directory.Delete(destinationDir, recursive: true);
        try
        {
            Directory.Move(sourceDir, destinationDir);
        }
        catch (IOException)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(sourceDir, file);
                string target = Path.Combine(destinationDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
            Directory.Delete(sourceDir, recursive: true);
        }
    }

    public static async Task<string> Sha256FileAsync(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 20];
        int read;
        while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            hash.AppendData(buffer, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public string[] ListClipMediaFiles(string id)
    {
        var files = new List<string>();
        try
        {
            if (Directory.Exists(ThumbsDir))
                files.AddRange(Directory.EnumerateFiles(ThumbsDir, id + "_*"));
            if (Directory.Exists(ProxiesDir))
                files.AddRange(Directory.EnumerateFiles(ProxiesDir, id + "_*"));
        }
        catch { /* best effort */ }
        return files.ToArray();
    }

    public static long DirectorySize(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(f).Length; } catch { /* skip */ }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    public static long GetFreeBytes(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string? bestRoot = null;
            long bestFree = 0;
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    string root = drive.RootDirectory.FullName;
                    if (!full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                    if (bestRoot == null || root.Length > bestRoot.Length)
                    {
                        bestRoot = root;
                        bestFree = drive.AvailableFreeSpace;
                    }
                }
                catch { /* skipped drives / not-ready media */ }
            }
            return bestFree;
        }
        catch
        {
            return 0;
        }
    }
}
