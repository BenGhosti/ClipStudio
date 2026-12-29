using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ClipStudio.Core;

/// <summary>Settings of the ClipStudio Cloud mode (config\settings.json → "Cloud").</summary>
public sealed class CloudSettings
{
    public bool Enabled { get; set; }
    public string PublicUrl { get; set; } = string.Empty;
    public string LanUrl { get; set; } = string.Empty;
    public bool UseLanPreferentially { get; set; } = true;
    public bool UseLanForUploads { get; set; } = true;
    /// <summary>Device token (csd_…), DPAPI-protected on Windows ("dpapi:…"; "plain:…" fallback).</summary>
    public string DeviceToken { get; set; } = string.Empty;
    public string DeviceName { get; set; } = Environment.MachineName;
    public bool UploadAuto { get; set; } = true;
    public bool UploadOnlyOnLan { get; set; } = false;
    /// <summary>keepAll | days | maxGb | cloudOnly</summary>
    public string RetentionMode { get; set; } = "keepAll";
    public int RetentionDays { get; set; } = 30;
    public int RetentionMaxGb { get; set; } = 50;
    public int CacheMaxGb { get; set; } = 10;

    /// <summary>True for absolute http:// or https:// URLs with a host (LAN URLs may use plain HTTP).</summary>
    public static bool IsHttpUrl(string? value) =>
        Uri.TryCreate((value ?? string.Empty).Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrWhiteSpace(uri.Host);

    /// <summary>True for absolute https:// URLs with a host (required for the public URL: tokens must never travel in clear text).</summary>
    public static bool IsHttpsUrl(string? value) =>
        Uri.TryCreate((value ?? string.Empty).Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrWhiteSpace(uri.Host);

    public void Normalize()
    {
        PublicUrl = (PublicUrl ?? string.Empty).Trim();
        LanUrl = (LanUrl ?? string.Empty).Trim();
        DeviceToken = (DeviceToken ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(DeviceName)) DeviceName = Environment.MachineName;
        if (DeviceName.Length > 80) DeviceName = DeviceName[..80];
        RetentionMode = (RetentionMode ?? "keepAll").Trim().ToLowerInvariant();
        if (RetentionMode is not ("keepall" or "days" or "maxgb" or "cloudonly")) RetentionMode = "keepAll";
        RetentionMode = RetentionMode switch { "keepall" => "keepAll", "maxgb" => "maxGb", "cloudonly" => "cloudOnly", _ => RetentionMode };
        RetentionDays = Math.Clamp(RetentionDays, 1, 3650);
        RetentionMaxGb = Math.Clamp(RetentionMaxGb, 1, 100000);
        CacheMaxGb = Math.Clamp(CacheMaxGb, 1, 100000);
    }

    /// <summary>True when cloud mode is enabled and the minimum configuration (URL + token) is present.</summary>
    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(GetConfiguredBaseUrl()) && !string.IsNullOrWhiteSpace(CloudToken.Unprotect(DeviceToken));

    public string GetConfiguredBaseUrl()
    {
        string lan = (LanUrl ?? string.Empty).Trim().TrimEnd('/');
        string pub = (PublicUrl ?? string.Empty).Trim().TrimEnd('/');
        return lan.Length > 0 ? lan : pub;
    }

    public string RetentionModeLabel => RetentionMode switch
    {
        "days" => $"Keep last {RetentionDays} days",
        "maxGb" => $"Keep up to {RetentionMaxGb} GB",
        "cloudOnly" => "Cloud only (evict after verified upload)",
        _ => "Keep everything"
    };
}

/// <summary>Protects the cloud device token at rest with Windows DPAPI (current user), with a plain fallback.</summary>
public static class CloudToken
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static bool IsProtected(string? stored) => stored != null && stored.StartsWith(DpapiPrefix, StringComparison.Ordinal);

    /// <summary>Encrypts a token for storage. Empty input returns an empty string.</summary>
    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(plain);
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                var input = new DataBlob { cbData = bytes.Length, pbData = ptr };
                if (CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output))
                {
                    try
                    {
                        byte[] outBytes = new byte[output.cbData];
                        Marshal.Copy(output.pbData, outBytes, 0, output.cbData);
                        return DpapiPrefix + Convert.ToBase64String(outBytes);
                    }
                    finally { LocalFree(output.pbData); }
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { /* fall back to plain below */ }
        return PlainPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
    }

    /// <summary>Returns the plain token or an empty string when the stored value cannot be decrypted (e.g. other Windows user).</summary>
    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return string.Empty;
        stored = stored.Trim();
        try
        {
            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[PlainPrefix.Length..]));
            if (!stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                // Legacy/plain token typed directly into settings.json.
                return stored.StartsWith("csd_", StringComparison.Ordinal) ? stored : string.Empty;
            }
            byte[] data = Convert.FromBase64String(stored[DpapiPrefix.Length..]);
            IntPtr ptr = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, ptr, data.Length);
                var input = new DataBlob { cbData = data.Length, pbData = ptr };
                if (CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output))
                {
                    try
                    {
                        byte[] outBytes = new byte[output.cbData];
                        Marshal.Copy(output.pbData, outBytes, 0, output.cbData);
                        return Encoding.UTF8.GetString(outBytes);
                    }
                    finally { LocalFree(output.pbData); }
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>Well-known cloud cache locations below the data folder.</summary>
public static class CloudPaths
{
    public static string CloudCacheDir(string dataDir) => Path.Combine(dataDir, "cache", "cloud");
    public static string PlaybackCacheDir(string dataDir) => Path.Combine(CloudCacheDir(dataDir), "playback");
    public static string PlaybackCacheFile(string dataDir, string clipId) => Path.Combine(PlaybackCacheDir(dataDir), SanitizeId(clipId) + ".mkv");
    public static string IndexCacheFile(string dataDir) => Path.Combine(CloudCacheDir(dataDir), "clips-index.json");
    public static string UploadQueueFile(string dataDir) => Path.Combine(dataDir, "config", "cloud-queue.json");

    public static string SanitizeId(string? id)
    {
        string s = new((id ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
        return s.Length == 0 ? "clip" : s.Length > 40 ? s[..40] : s;
    }
}

/// <summary>SHA-256 helper for local cloud verification (shared by uploads and retention).</summary>
public static class CloudHash
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long Ticks, string Sha)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<string> Sha256FileAsync(string path, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long length = Math.Max(1, fs.Length);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 20];
        long done = 0;
        int read;
        while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            done += read;
            progress?.Report(Math.Min(1.0, done / (double)length));
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static string? TrySha256File(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var fi = new FileInfo(path);
            string key = Path.GetFullPath(path);
            if (Cache.TryGetValue(key, out var cached) && cached.Length == fi.Length && cached.Ticks == fi.LastWriteTimeUtc.Ticks)
                return cached.Sha;
            string sha = Sha256FileAsync(path).GetAwaiter().GetResult();
            Cache[key] = (fi.Length, fi.LastWriteTimeUtc.Ticks, sha);
            return sha;
        }
        catch { return null; }
    }
}
