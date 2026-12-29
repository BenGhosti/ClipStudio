using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipStudio.Core;

public sealed class CloudApiException : Exception
{
    public int StatusCode { get; }
    public string Code { get; }
    public CloudApiException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public bool IsAuthError => StatusCode == 401 || StatusCode == 403;
}

public sealed class CloudClipDto
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string DisplayTitle { get; set; } = string.Empty;
    public string? RecordedAtUtc { get; set; }
    public int RecordedOffsetMin { get; set; }
    public double Duration { get; set; }
    public string? Mode { get; set; }
    public string? Source { get; set; }
    public string? Monitors { get; set; }
    public int VideoTracks { get; set; }
    public int AudioTracks { get; set; }
    public string[] VideoTitles { get; set; } = [];
    public string[] AudioTitles { get; set; } = [];
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public string? Encoder { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public double Bitrate { get; set; }
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public string? OriginalFileName { get; set; }
    public string? MedalSourceId { get; set; }
    public string? UploadedAt { get; set; }
    public string? UpdatedAt { get; set; }
    public bool PendingRetag { get; set; }
    public int Version { get; set; }

    public LibraryClip ToLibraryClip()
    {
        DateTimeOffset recorded = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(RecordedAtUtc) &&
            DateTimeOffset.TryParse(RecordedAtUtc, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
            recorded = parsed.ToUniversalTime();
        return new LibraryClip
        {
            Id = Id,
            FileName = string.Empty,
            FilePath = string.Empty,
            Title = Title,
            RecordedAtUtc = recorded,
            RecordedOffsetMinutes = RecordedOffsetMin,
            DurationSeconds = Duration,
            Mode = Mode ?? "external",
            Source = Source ?? "clipstudio",
            Monitors = Monitors ?? string.Empty,
            VideoTracks = VideoTracks,
            AudioTracks = AudioTracks,
            VideoTitles = LibraryClip.JoinTitles(VideoTitles ?? []),
            AudioTitles = LibraryClip.JoinTitles(AudioTitles ?? []),
            VideoCodec = VideoCodec ?? string.Empty,
            AudioCodec = AudioCodec ?? string.Empty,
            Encoder = Encoder ?? string.Empty,
            Width = Width,
            Height = Height,
            Fps = Fps,
            BitrateMbps = Bitrate,
            SizeBytes = SizeBytes,
            MedalSourceId = MedalSourceId,
            OriginalFileName = OriginalFileName,
            IsCloudOnly = true,
            IsCloud = true,
            CloudUpdatedAt = UpdatedAt,
            CloudSha256 = Sha256,
            DeviceName = DeviceName
        };
    }
}

public sealed class CloudDeletedDto
{
    public string Id { get; set; } = string.Empty;
    public string? DeletedAt { get; set; }
    public string? UpdatedAt { get; set; }
}

public sealed class CloudListResult
{
    public string? Cursor { get; set; }
    public List<CloudClipDto> Clips { get; set; } = [];
    public List<CloudDeletedDto> Deleted { get; set; } = [];
    public bool NotModified { get; set; }
    public string? ETag { get; set; }
}

public sealed class CloudHealth
{
    public string Status { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string InstanceName { get; set; } = string.Empty;
    public int Clips { get; set; }
}

public sealed class CloudTestResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = string.Empty;
    public string BaseUrl { get; init; } = string.Empty;
    public string? InstanceName { get; init; }
    public string? Version { get; init; }
}

/// <summary>
/// HTTP client for the ClipStudio Cloud server. Chooses between the LAN URL (quick health probe, cached 5 min) and
/// the public URL, authenticates with the device bearer token and never logs tokens or URLs with secrets.
/// </summary>
public sealed class CloudClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    // Redirects are disabled: a reverse proxy must not be able to downgrade https:// to http:// or forward the
    // bearer token to another origin. Correct server URLs never redirect the API endpoints.
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    { Timeout = Timeout.InfiniteTimeSpan };
    private readonly object _gate = new();
    private AppSettings _settings;
    private string? _cachedBase;
    private string _cacheKey = string.Empty;
    private DateTime _cacheUntilUtc = DateTime.MinValue;

    public CloudClient(AppSettings settings) => _settings = settings;

    public void Dispose() => _http.Dispose();

    public AppSettings Settings => _settings;

    public void UpdateSettings(AppSettings settings)
    {
        lock (_gate)
        {
            _settings = settings;
            _cachedBase = null;
            _cacheUntilUtc = DateTime.MinValue;
        }
    }

    public string CurrentBaseUrl
    {
        get { lock (_gate) return _cachedBase ?? PickStaticBase(_settings.Cloud); }
    }

    private static string TrimUrl(string? url) => (url ?? string.Empty).Trim().TrimEnd('/');

    // Only well-formed URLs are ever used: the public URL must be https://, the LAN URL may be http:// or https://.
    private static string PublicUrlOf(CloudSettings c)
    {
        string pub = TrimUrl(c.PublicUrl);
        return CloudSettings.IsHttpsUrl(pub) ? pub : string.Empty;
    }

    private static string LanUrlOf(CloudSettings c)
    {
        string lan = TrimUrl(c.LanUrl);
        return CloudSettings.IsHttpUrl(lan) ? lan : string.Empty;
    }

    private static string PickStaticBase(CloudSettings c)
    {
        string lan = LanUrlOf(c);
        string pub = PublicUrlOf(c);
        if (c.UseLanPreferentially && lan.Length > 0) return lan;
        return pub.Length > 0 ? pub : lan;
    }

    private string Token => CloudToken.Unprotect(_settings.Cloud.DeviceToken);

    private string RequireToken()
    {
        string token = Token;
        if (string.IsNullOrEmpty(token)) throw new CloudApiException(401, "no_token", "No cloud device token is configured.");
        return token;
    }

    private string CacheKey(CloudSettings c) => $"{PublicUrlOf(c)}|{LanUrlOf(c)}|{c.UseLanPreferentially}|{c.UseLanForUploads}";

    /// <summary>Resolves the effective base URL: LAN when configured/preferred and reachable, else public (fallback).</summary>
    public async Task<string> ResolveBaseUrlAsync(bool forUpload, CancellationToken ct = default)
    {
        AppSettings settings = _settings;
        var c = settings.Cloud;
        string pub = PublicUrlOf(c);
        string lan = LanUrlOf(c);
        string key = CacheKey(c);
        bool requireLan = forUpload && c.UploadOnlyOnLan;
        lock (_gate)
        {
            if (!requireLan && _cachedBase != null && _cacheKey == key && DateTime.UtcNow < _cacheUntilUtc) return _cachedBase;
        }

        string chosen;
        bool preferLan = lan.Length > 0 && (requireLan || (c.UseLanPreferentially && (!forUpload || c.UseLanForUploads)));
        if (preferLan)
        {
            bool lanOk = await ProbeHealthAsync(lan, ct).ConfigureAwait(false) != null;
            if (requireLan && !lanOk)
                throw new CloudApiException(0, "lan_only", "LAN URL is not reachable (uploads only on LAN).");
            chosen = lanOk ? lan : (pub.Length > 0 ? pub : lan);
        }
        else
        {
            chosen = pub.Length > 0 ? pub : lan;
        }
        if (chosen.Length == 0) throw new CloudApiException(0, "not_configured", "Cloud URL is not configured (the public URL must use https://; the LAN URL may use http:// on a local network).");

        lock (_gate)
        {
            if (!requireLan)
            {
                _cachedBase = chosen;
                _cacheKey = key;
                _cacheUntilUtc = DateTime.UtcNow.AddMinutes(5);
            }
        }
        return chosen;
    }

    private async Task<CloudHealth?> ProbeHealthAsync(string baseUrl, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMilliseconds(1500));
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/health");
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            string json = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<CloudHealth>(json, JsonOpts);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<CloudTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        try
        {
            var c = _settings.Cloud;
            string baseUrl = await ResolveBaseUrlAsync(forUpload: false, ct).ConfigureAwait(false);
            var health = await ProbeHealthAsync(baseUrl, ct).ConfigureAwait(false);
            if (health == null) return new CloudTestResult { Ok = false, BaseUrl = baseUrl, Message = "Server is not reachable at " + baseUrl + "." };
            string token = RequireToken();
            // Authenticated probe: an incremental list request that cannot expose/alter data.
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/clips?since=9999-12-31T23:59:59.9999999Z");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                var err = ParseError(res.StatusCode, body);
                string msg = err.IsAuthError ? "The server rejected the device token (" + err.Message + ")" : err.Message;
                return new CloudTestResult { Ok = false, BaseUrl = baseUrl, Message = msg, InstanceName = health.InstanceName, Version = health.Version };
            }
            bool usedLan = string.Equals(baseUrl, LanUrlOf(c), StringComparison.OrdinalIgnoreCase);
            return new CloudTestResult
            {
                Ok = true,
                BaseUrl = baseUrl,
                InstanceName = health.InstanceName,
                Version = health.Version,
                Message = $"Connected to {health.InstanceName} ({baseUrl}, {(usedLan ? "LAN" : "public URL")}). {health.Clips} clip(s) in the cloud."
            };
        }
        catch (CloudApiException ex)
        {
            return new CloudTestResult { Ok = false, Message = ex.Message };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new CloudTestResult { Ok = false, Message = "Connection test was cancelled." };
        }
        catch (Exception ex)
        {
            return new CloudTestResult { Ok = false, Message = "Connection failed: " + ex.Message };
        }
    }

    public async Task<CloudListResult> ListAsync(CancellationToken ct = default, string? ifNoneMatch = null)
    {
        string token = RequireToken();
        string baseUrl = await ResolveBaseUrlAsync(forUpload: false, ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/clips");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrWhiteSpace(ifNoneMatch)) req.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        string? etag = res.Headers.ETag?.Tag;
        if (res.StatusCode == HttpStatusCode.NotModified)
            return new CloudListResult { NotModified = true, ETag = etag ?? ifNoneMatch };
        string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw ParseError(res.StatusCode, body);
        var result = JsonSerializer.Deserialize<CloudListResult>(body, JsonOpts) ?? new CloudListResult();
        result.ETag = etag;
        return result;
    }

    public async Task<CloudClipDto> UploadAsync(string filePath, string clipId, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string token = RequireToken();
        if (!File.Exists(filePath)) throw new FileNotFoundException("Clip file not found.", filePath);
        string baseUrl = await ResolveBaseUrlAsync(forUpload: true, ct).ConfigureAwait(false);
        var hashProgress = progress == null ? null : new Progress<double>(p => progress.Report(p * 5.0));
        string sha = await CloudHash.Sha256FileAsync(filePath, hashProgress, ct).ConfigureAwait(false);
        long length = new FileInfo(filePath).Length;

        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/v1/clips");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("X-Clip-Id", clipId);
        req.Headers.TryAddWithoutValidation("X-File-Name", Path.GetFileName(filePath));
        req.Headers.TryAddWithoutValidation("X-Client-Sha256", sha);
        var content = new ProgressFileContent(filePath, length, p => progress?.Report(5.0 + p * 95.0));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Content = content;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromHours(2));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw ParseError(res.StatusCode, body);
        var dto = JsonSerializer.Deserialize<CloudClipDto>(body, JsonOpts) ?? throw new CloudApiException((int)res.StatusCode, "invalid_response", "The server returned an empty clip response.");
        if (!string.IsNullOrEmpty(dto.Sha256) && !string.Equals(dto.Sha256, sha, StringComparison.OrdinalIgnoreCase))
            throw new CloudApiException(0, "sha_mismatch", "The server confirmed a different SHA-256 than the uploaded file.");
        progress?.Report(100);
        return dto;
    }

    public async Task<CloudClipDto> PatchTitleAsync(string clipId, string title, CancellationToken ct = default)
    {
        string token = RequireToken();
        string baseUrl = await ResolveBaseUrlAsync(forUpload: false, ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Patch, baseUrl + "/api/v1/clips/" + Uri.EscapeDataString(clipId));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = new StringContent(JsonSerializer.Serialize(new { title }), Encoding.UTF8, "application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw ParseError(res.StatusCode, body);
        return JsonSerializer.Deserialize<CloudClipDto>(body, JsonOpts) ?? throw new CloudApiException((int)res.StatusCode, "invalid_response", "The server returned an empty clip response.");
    }

    public async Task DeleteClipAsync(string clipId, CancellationToken ct = default)
    {
        string token = RequireToken();
        string baseUrl = await ResolveBaseUrlAsync(forUpload: false, ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Delete, baseUrl + "/api/v1/clips/" + Uri.EscapeDataString(clipId));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.NoContent || res.StatusCode == HttpStatusCode.NotFound || res.StatusCode == HttpStatusCode.Gone) return;
        if (!res.IsSuccessStatusCode) throw ParseError(res.StatusCode, body);
    }

    public string StreamUrl(string clipId, string? baseUrl = null) =>
        (string.IsNullOrWhiteSpace(baseUrl) ? CurrentBaseUrl : baseUrl.TrimEnd('/')) + "/api/v1/clips/" + Uri.EscapeDataString(clipId) + "/stream";

    public string? StreamHeaders
    {
        get
        {
            string token = Token;
            return string.IsNullOrEmpty(token) ? null : "Authorization: Bearer " + token + "\r\n";
        }
    }

    public async Task<byte[]?> DownloadThumbAsync(string clipId, CancellationToken ct = default)
    {
        try
        {
            string token = RequireToken();
            string baseUrl = await ResolveBaseUrlAsync(forUpload: false, ct).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/clips/" + Uri.EscapeDataString(clipId) + "/thumb");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return await res.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    public async Task<string> DownloadClipAsync(string clipId, string targetPath, IProgress<double>? progress = null, CancellationToken ct = default,
        string? expectedSha256 = null, long expectedSize = 0)
    {
        string token = RequireToken();
        string baseUrl = await ResolveBaseUrlAsync(forUpload: false, ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/clips/" + Uri.EscapeDataString(clipId) + "/stream");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromHours(2));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            throw ParseError(res.StatusCode, body);
        }
        long total = res.Content.Headers.ContentLength ?? 0;
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        string tmp = targetPath + ".download.tmp";
        try
        {
            string actualSha;
            long done = 0;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
                try
                {
                    int n;
                    while ((n = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false)) > 0)
                    {
                        hasher.AppendData(buffer, 0, n);
                        await dst.WriteAsync(buffer.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                        done += n;
                        if (total > 0) progress?.Report(Math.Min(1.0, done / (double)total));
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
                await dst.FlushAsync(cts.Token).ConfigureAwait(false);
            }
            actualSha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (expectedSize > 0 && done != expectedSize)
                throw new CloudApiException(0, "size_mismatch", $"Downloaded clip size {done} does not match the cloud index ({expectedSize}).");
            if (!string.IsNullOrWhiteSpace(expectedSha256) && !string.Equals(actualSha, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new CloudApiException(0, "sha_mismatch", "Downloaded clip checksum does not match the cloud index.");
            File.Move(tmp, targetPath, overwrite: true);
            progress?.Report(1.0);
            return targetPath;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            throw;
        }
    }

    private static CloudApiException ParseError(HttpStatusCode status, string body)
    {
        int statusCode = (int)status;
        if (statusCode is 301 or 302 or 303 or 307 or 308)
            return new CloudApiException(statusCode, "redirect", "The cloud server returned a redirect. Check the configured URL (the public URL must use https:// and point directly to the server).");
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string code = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "error" : "error";
            string message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(message)) message = $"Cloud request failed ({(int)status}).";
            return new CloudApiException((int)status, code, message);
        }
        catch (JsonException)
        {
            return new CloudApiException((int)status, "http_error", $"Cloud request failed ({(int)status}).");
        }
    }

    /// <summary>HttpContent that streams a file with upload progress reporting (single pass, no buffering).</summary>
    private sealed class ProgressFileContent : HttpContent
    {
        private readonly string _path;
        private readonly long _length;
        private readonly Action<double> _report;

        public ProgressFileContent(string path, long length, Action<double> report)
        {
            _path = path;
            _length = length;
            _report = report;
            Headers.ContentLength = length;
        }

        protected override bool TryComputeLength(out long length) { length = _length; return true; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
            try
            {
                long sent = 0, lastTicks = 0;
                int n;
                while ((n = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await stream.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    sent += n;
                    long now = Environment.TickCount64;
                    if (now - lastTicks >= 120 || sent >= _length)
                    {
                        lastTicks = now;
                        _report(_length > 0 ? Math.Min(1.0, sent / (double)_length) : 1.0);
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
    }
}
