using System.Net;
using System.Text.Json;

namespace ClipStudio.Core;

/// <summary>Describes a newer ClipStudio release found on GitHub.</summary>
public sealed class UpdateInfo
{
    public Version LatestVersion { get; init; } = new(0, 0, 0);
    public string Tag { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public string? InstallerUrl { get; init; }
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

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ClipStudio-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return client;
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
            string? installerUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    string download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                    if (download.Length == 0 || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    bool isSetup = name.StartsWith("ClipStudio-Setup", StringComparison.OrdinalIgnoreCase);
                    if (installerUrl == null || isSetup) installerUrl = download;
                    if (isSetup) break;
                }
            }
            var info = new UpdateInfo
            {
                LatestVersion = latest,
                Tag = tag,
                ReleaseUrl = releaseUrl,
                InstallerUrl = installerUrl,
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
