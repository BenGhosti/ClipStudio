using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ClipStudio.Cloud.Tests;

internal static class TestEnv
{
    public static string RepoRoot { get; private set; } = string.Empty;
    public static string ServerDll { get; private set; } = string.Empty;
    public static string FfmpegPath { get; private set; } = string.Empty;
    public static string FfprobePath { get; private set; } = string.Empty;

    public static bool Initialize()
    {
        string dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string config = Directory.GetParent(dir)?.Name ?? "Debug";
        string? root = dir;
        while (!string.IsNullOrEmpty(root) && !File.Exists(Path.Combine(root, "ClipStudio.slnx")))
            root = Directory.GetParent(root)?.FullName;
        if (string.IsNullOrEmpty(root)) throw new InvalidOperationException("Repository root (ClipStudio.slnx) not found.");
        RepoRoot = root;
        ServerDll = Path.Combine(root, "server", "ClipStudio.Cloud", "bin", config, "net10.0", "ClipStudio.Cloud.dll");

        string? ffmpeg = Environment.GetEnvironmentVariable("CLIPSTUDIO_TEST_FFMPEG");
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe");
            if (File.Exists(local)) ffmpeg = local;
        }
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
        {
            foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(p.Trim('"'), OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
                if (File.Exists(candidate)) { ffmpeg = candidate; break; }
            }
        }
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg)) return false;
        FfmpegPath = ffmpeg;
        string sibling = Path.Combine(Path.GetDirectoryName(ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        FfprobePath = File.Exists(sibling) ? sibling : ffmpeg.Replace("ffmpeg", "ffprobe");
        return File.Exists(ServerDll);
    }
}

internal sealed class TestServer : IAsyncDisposable
{
    public string Root { get; private set; } = string.Empty;
    public string ClipsDir { get; private set; } = string.Empty;
    public string AppDir { get; private set; } = string.Empty;
    public string BaseUrl { get; private set; } = string.Empty;
    public string AdminPassword { get; private set; } = string.Empty;
    public Process Process { get; private set; } = null!;
    private readonly StringBuilder _logs = new();

    public string LogText { get { lock (_logs) return _logs.ToString(); } }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static ProcessStartInfo BuildStartInfo(string clipsDir, string appDir, string baseUrl, string adminUser, string? adminPassword,
        string instanceName, string transcode, string? baseUrlForLinks = null, IDictionary<string, string>? extraEnv = null)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(TestEnv.ServerDll)!
        };
        psi.ArgumentList.Add(TestEnv.ServerDll);
        psi.Environment["ASPNETCORE_URLS"] = baseUrl;
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["CLIPSTUDIO__DATA_CLIPS"] = clipsDir;
        psi.Environment["CLIPSTUDIO__DATA_APP"] = appDir;
        psi.Environment["CLIPSTUDIO__BASEURL"] = baseUrlForLinks ?? baseUrl;
        psi.Environment["CLIPSTUDIO__INSTANCE_NAME"] = instanceName;
        psi.Environment["CLIPSTUDIO__ADMIN_USER"] = adminUser;
        if (adminPassword != null) psi.Environment["CLIPSTUDIO__ADMIN_PASSWORD"] = adminPassword;
        else psi.Environment.Remove("CLIPSTUDIO__ADMIN_PASSWORD");
        psi.Environment["CLIPSTUDIO__TRANSCODE"] = transcode;
        psi.Environment["CLIPSTUDIO__FFMPEG"] = TestEnv.FfmpegPath;
        psi.Environment["CLIPSTUDIO__FFPROBE"] = TestEnv.FfprobePath;
        psi.Environment["CLIPSTUDIO__PROXY_MAX_HEIGHT"] = "720";
        if (extraEnv != null) foreach (var kv in extraEnv) psi.Environment[kv.Key] = kv.Value;
        return psi;
    }

    public static async Task<TestServer> StartAsync(string? root = null, string? clipsDir = null, string? appDir = null,
        string adminPassword = "Test-Admin-Pass-12345", string instanceName = "Test Cloud", string transcode = "cpu",
        IDictionary<string, string>? extraEnv = null)
    {
        root ??= Path.Combine(Path.GetTempPath(), "opencode", "cloudtests", Guid.NewGuid().ToString("N"));
        clipsDir ??= Path.Combine(root, "clips");
        appDir ??= Path.Combine(root, "app");
        Directory.CreateDirectory(clipsDir);
        Directory.CreateDirectory(appDir);
        int port = FreePort();
        string baseUrl = $"http://127.0.0.1:{port}";
        var psi = BuildStartInfo(clipsDir, appDir, baseUrl, "admin", adminPassword, instanceName, transcode, extraEnv: extraEnv);

        var server = new TestServer { Root = root, ClipsDir = clipsDir, AppDir = appDir, BaseUrl = baseUrl, AdminPassword = adminPassword };
        var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (server._logs) server._logs.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (server._logs) server._logs.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        server.Process = proc;

        using var probe = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < deadline)
        {
            if (proc.HasExited) throw new InvalidOperationException($"Server exited early with code {proc.ExitCode}.\n{server.LogText}");
            try
            {
                var res = await probe.GetAsync("/api/v1/health");
                if (res.IsSuccessStatusCode) return server;
            }
            catch { /* not up yet */ }
            await Task.Delay(150);
        }
        await server.DisposeAsync();
        throw new TimeoutException("Server did not become healthy.\n" + server.LogText);
    }

    /// <summary>Starts a server that is expected to fail (e.g. missing admin password) and returns the exit code and logs.</summary>
    public static async Task<(int ExitCode, string Logs)> RunExpectingExitAsync(string? adminPassword, string root)
    {
        string clips = Path.Combine(root, "clips");
        string app = Path.Combine(root, "app");
        Directory.CreateDirectory(clips);
        Directory.CreateDirectory(app);
        int port = FreePort();
        string baseUrl = $"http://127.0.0.1:{port}";
        var psi = BuildStartInfo(clips, app, baseUrl, "admin", adminPassword, "Test Cloud", "cpu");
        var logs = new StringBuilder();
        var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (logs) logs.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (logs) logs.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        bool exited = await Task.Run(() => proc.WaitForExit(15000));
        if (!exited)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            proc.WaitForExit(3000);
        }
        else
        {
            proc.WaitForExit(); // flush async output readers
        }
        int code = exited ? proc.ExitCode : -999;
        proc.Dispose();
        lock (logs) return (code, logs.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Process != null && !Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await Process.WaitForExitAsync(cts.Token); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
        Process?.Dispose();
        for (int i = 0; i < 5; i++)
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); break; }
            catch { await Task.Delay(150); }
        }
    }
}

internal sealed class TestClient : IDisposable
{
    public HttpClient Http { get; }
    public string? Csrf { get; set; }
    public string? Bearer { get; set; }

    public TestClient(string baseUrl)
    {
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true, AllowAutoRedirect = false };
        Http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(90) };
    }

    public async Task<(HttpStatusCode Status, JsonElement Body, string Raw, HttpResponseMessage Response)> SendAsync(
        HttpMethod method, string path, object? json = null, bool csrf = false, IDictionary<string, string>? headers = null,
        HttpContent? content = null, bool useBearer = true)
    {
        using var req = new HttpRequestMessage(method, path);
        if (json != null) req.Content = new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
        if (content != null) req.Content = content;
        if (csrf && !string.IsNullOrEmpty(Csrf)) req.Headers.TryAddWithoutValidation("X-CSRF", Csrf);
        if (useBearer && !string.IsNullOrEmpty(Bearer)) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Bearer);
        if (headers != null) foreach (var kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        var res = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
        byte[] bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        string raw = Encoding.UTF8.GetString(bytes);
        JsonElement body = default;
        string? mediaType = res.Content.Headers.ContentType?.MediaType;
        if (raw.Length > 0 && mediaType != null && mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = JsonDocument.Parse(raw);
            body = doc.RootElement.Clone();
        }
        return (res.StatusCode, body, raw, res);
    }

    public async Task<(HttpStatusCode Status, byte[] Bytes, HttpResponseMessage Response)> GetBytesAsync(string path, IDictionary<string, string>? headers = null, bool useBearer = true)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        if (useBearer && !string.IsNullOrEmpty(Bearer)) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Bearer);
        if (headers != null) foreach (var kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        var res = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
        byte[] bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        return (res.StatusCode, bytes, res);
    }

    public async Task<JsonElement> LoginAsync(string username, string password)
    {
        var res = await SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username, password });
        Assert.True(res.Status == HttpStatusCode.OK, $"login should succeed, got {(int)res.Status}: {res.Raw}");
        Csrf = res.Body.GetProperty("csrf").GetString();
        return res.Body;
    }

    public void Dispose() => Http.Dispose();
}

internal static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new Exception("Assertion failed: " + message);
    }

    public static void Eq<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new Exception($"Assertion failed: {what}: expected '{expected}', got '{actual}'");
    }

    public static string Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p))
            throw new Exception($"Assertion failed: property '{name}' missing in {e}");
        return p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : p.ToString();
    }

    public static bool Has(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out _);

    public static string[] Arr(JsonElement e, string name)
    {
        Assert.True(e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array, $"array '{name}' missing");
        return p.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToArray();
    }
}

internal static class TestJson
{
    public static async Task<JsonElement> ReadJsonFileAsync(string path) => JsonDocument.Parse(await File.ReadAllTextAsync(path)).RootElement.Clone();

    public static async Task<string> Sha256Async(string path)
    {
        await using var fs = File.OpenRead(path);
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(await sha.ComputeHashAsync(fs)).ToLowerInvariant();
    }
}
