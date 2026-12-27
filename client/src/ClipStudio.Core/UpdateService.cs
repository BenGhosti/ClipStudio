using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipStudio.Core;

/// <summary>Describes a newer ClipStudio release found on GitHub.</summary>
public sealed class UpdateInfo
{
    public Version LatestVersion { get; init; } = new(0, 0, 0);
    public string Tag { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public string? InstallerUrl { get; init; }
    public string? ChecksumUrl { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
}

/// <summary>Result of an update check (never throws to the caller).</summary>
public sealed class UpdateCheckResult
{
    public bool Ok { get; init; }
    /// <summary>Set only when the latest GitHub release is newer than the installed version.</summary>
    public UpdateInfo? Update { get; init; }
    public string? Error { get; init; }
    public string? LatestTag { get; init; }
}

/// <summary>
/// Checks the public GitHub release feed of ClipStudio for a newer version.
/// Works without any token; silently reports errors when offline or rate-limited.
/// </summary>
public static class UpdateService
{
    public const string ReleasesApiUrl = "https://api.github.com/repos/BenGhosti/ClipStudio/releases/latest";

    private static readonly HttpClient Http = CreateHttp(TimeSpan.FromSeconds(8));
    private static readonly HttpClient DownloadHttp = CreateHttp(Timeout.InfiniteTimeSpan);

    private static HttpClient CreateHttp(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ClipStudio-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public static string UpdatesDirectory => Path.Combine(AppPaths.BootstrapDir, "updates");

    /// <summary>Local path where the installer of this release is (or will be) stored after download.</summary>
    public static string GetInstallerPath(UpdateInfo info) =>
        Path.Combine(UpdatesDirectory, $"ClipStudio-Setup-{info.LatestVersion.ToString(3)}.exe");

    public static string GetChecksumPath(UpdateInfo info) => GetInstallerPath(info) + ".sha256";

    public static bool IsInstallerDownloaded(UpdateInfo info)
    {
        try
        {
            string path = GetInstallerPath(info);
            return File.Exists(path) && new FileInfo(path).Length > 1_000_000 && ReadExpectedSha(info) != null;
        }
        catch { return false; }
    }

    /// <summary>Parses a SHA256SUMS manifest (formats: "hash *name", "hash  name", "SHA256 (name) = hash").</summary>
    public static string? ParseChecksumManifest(string manifest, string fileName)
    {
        if (string.IsNullOrWhiteSpace(manifest) || string.IsNullOrWhiteSpace(fileName)) return null;
        string wanted = Path.GetFileName(fileName).Trim();
        foreach (string raw in manifest.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            // sha256sum style: "<64 hex>  <name>" or "<64 hex> *<name>"
            if (line.Length > 66 && IsHex64(line.AsSpan(0, 64)))
            {
                string rest = line[64..].TrimStart();
                if (rest.StartsWith('*')) rest = rest[1..];
                if (string.Equals(rest.Trim(), wanted, StringComparison.OrdinalIgnoreCase)) return line[..64].ToLowerInvariant();
            }
            // BSD style: "SHA256 (name) = <64 hex>"
            int open = line.IndexOf('('), close = line.IndexOf(')');
            if (open > 0 && close > open && line.Contains('='))
            {
                string name = line[(open + 1)..close].Trim();
                string hex = line[(line.IndexOf('=') + 1)..].Trim();
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase) && hex.Length == 64 && IsHex64(hex)) return hex.ToLowerInvariant();
            }
        }
        return null;
    }

    private static bool IsHex64(ReadOnlySpan<char> s)
    {
        if (s.Length != 64) return false;
        foreach (char c in s)
        {
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    public static string? ReadExpectedSha(UpdateInfo info)
    {
        try
        {
            string sidecar = GetChecksumPath(info);
            if (!File.Exists(sidecar)) return null;
            string text = File.ReadAllText(sidecar).Trim().ToLowerInvariant();
            return text.Length == 64 && IsHex64(text) ? text : null;
        }
        catch { return null; }
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 20];
        int read;
        while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            hash.AppendData(buffer, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Verifies a downloaded installer against its stored SHA-256 sidecar (constant-time compare).</summary>
    public static bool VerifyDownloadedInstaller(UpdateInfo info, out string? error)
    {
        error = null;
        try
        {
            string path = GetInstallerPath(info);
            if (!File.Exists(path) || new FileInfo(path).Length < 1_000_000) { error = "The downloaded installer is missing or invalid."; return false; }
            string? expected = ReadExpectedSha(info);
            if (expected == null) { error = "No verified checksum is available for this update."; return false; }
            string actual = ComputeSha256Async(path).GetAwaiter().GetResult();
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected)))
            {
                error = "The installer checksum does not match the release manifest.";
                try { File.Delete(path); File.Delete(GetChecksumPath(info)); } catch { /* ignore */ }
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Downloads the installer asset of a release to the local updates folder (progress 0..1), verifying its SHA-256
    /// against the release's SHA256SUMS.txt manifest before accepting it.
    /// </summary>
    public static async Task<string> DownloadInstallerAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.InstallerUrl)) throw new InvalidOperationException("This release has no installer asset.");
        if (string.IsNullOrWhiteSpace(info.ChecksumUrl)) throw new InvalidOperationException("This release has no SHA-256 checksum manifest (SHA256SUMS.txt).");
        string target = GetInstallerPath(info);
        Directory.CreateDirectory(UpdatesDirectory);
        string manifest = await Http.GetStringAsync(info.ChecksumUrl, ct).ConfigureAwait(false);
        string? expected = ParseChecksumManifest(manifest, Path.GetFileName(target));
        if (expected == null) throw new InvalidOperationException("The release checksum manifest does not contain the installer.");
        string tmp = target + ".download";
        try
        {
            using var response = await DownloadHttp.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0;
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    read += n;
                    if (total > 0) progress?.Report(Math.Clamp(read / (double)total, 0, 1) * 0.97);
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            if (!File.Exists(tmp) || new FileInfo(tmp).Length < 1_000_000) throw new InvalidOperationException("The downloaded installer is invalid.");
            progress?.Report(0.98);
            string actual = await ComputeSha256Async(tmp, ct).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected)))
                throw new InvalidOperationException("The downloaded installer checksum does not match the release manifest.");
            File.Move(tmp, target, overwrite: true);
            File.WriteAllText(GetChecksumPath(info), expected);
            progress?.Report(1.0);
            // Keep only the current installer in the updates folder.
            try
            {
                foreach (var f in Directory.EnumerateFiles(UpdatesDirectory, "ClipStudio-Setup-*"))
                    if (!string.Equals(f, target, StringComparison.OrdinalIgnoreCase) && !string.Equals(f, GetChecksumPath(info), StringComparison.OrdinalIgnoreCase)) File.Delete(f);
            }
            catch { /* ignore cleanup errors */ }
            Log.Info($"Update installer downloaded and verified: {target} ({new FileInfo(target).Length} bytes, sha256={actual})");
            return target;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    /// <summary>Normalizes a version to 4 numeric components (missing parts become 0) for reliable comparisons.</summary>
    public static Version Normalize(Version? version)
    {
        if (version == null) return new Version(0, 0, 0, 0);
        return new Version(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build), 0);
    }

    /// <summary>Parses tags like <c>v2.3.3</c> or <c>2.3.3-beta1</c> into a numeric version.</summary>
    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string s = tag.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        int cut = s.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var parsed)) return false;
        if (parsed.Major < 0 || parsed.Minor < 0) return false;
        version = Normalize(parsed);
        return true;
    }

    public static bool IsNewer(Version latest, Version current) =>
        Normalize(latest).CompareTo(Normalize(current)) > 0;

    /// <summary>Queries the latest GitHub release and compares it with <paramref name="currentVersion"/>.</summary>
    public static async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var response = await Http.GetAsync(ReleasesApiUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult { Ok = false, Error = $"GitHub returned HTTP {(int)response.StatusCode}." };
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            if (!TryParseTag(tag, out var latest))
            {
                return new UpdateCheckResult { Ok = false, Error = "Unexpected release tag." };
            }
            string releaseUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
            string? notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;
            DateTimeOffset? published = root.TryGetProperty("published_at", out var pubEl) && pubEl.TryGetDateTimeOffset(out var dt) ? dt : null;
            string? installerUrl = null, checksumUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    string download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                    if (download.Length == 0) continue;
                    if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) checksumUrl = download;
                    else if (name.StartsWith("ClipStudio-Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        installerUrl = download;
                }
            }
            var info = new UpdateInfo
            {
                LatestVersion = latest,
                Tag = tag,
                ReleaseUrl = releaseUrl,
                InstallerUrl = installerUrl,
                ChecksumUrl = checksumUrl,
                Notes = notes,
                PublishedAt = published
            };
            bool newer = IsNewer(latest, currentVersion);
            Log.Info($"Update check: installed {Normalize(currentVersion)}, latest {latest} -> {(newer ? "update available" : "up to date")}");
            return new UpdateCheckResult { Ok = true, Update = newer ? info : null, LatestTag = tag };
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult { Ok = false, Error = "The request timed out." };
        }
        catch (Exception ex)
        {
            Log.Warn("Update check failed", ex);
            return new UpdateCheckResult { Ok = false, Error = "Could not reach GitHub." };
        }
    }
}
