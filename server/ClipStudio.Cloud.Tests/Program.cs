using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipStudio.Cloud.Tests;
using ClipStudio.Core;
using Microsoft.Data.Sqlite;

if (!TestEnv.Initialize())
{
    Console.WriteLine("SKIP: ffmpeg/ffprobe or the built ClipStudio.Cloud.dll was not found (build the solution first).");
    return 0;
}

string work = Path.Combine(Path.GetTempPath(), "opencode", "cloudtests", "run-" + Guid.NewGuid().ToString("N"));
string sampleDir = Path.Combine(work, "samples");
Directory.CreateDirectory(sampleDir);

TestServer? server = null;
TestClient? admin = null;
TestClient? deviceClient = null;
string deviceToken = "";
string deviceId = "";
string clipAId = "";
string clipAFileV2 = "";
string clipFId = "";
string clipAOriginalSha = "";
const string adminPassword = "Test-Admin-Pass-12345";

async Task EnsureFixtureAsync()
{
    if (server != null) return;
    server = await TestServer.StartAsync(root: Path.Combine(work, "server"), adminPassword: adminPassword, instanceName: "Test Cloud", transcode: "cpu");
    admin = new TestClient(server.BaseUrl);
    await admin.LoginAsync("admin", adminPassword);
    var created = await admin.SendAsync(HttpMethod.Post, "/api/v1/devices", json: new { name = "Test PC" }, csrf: true);
    Assert.Eq(created.Status, HttpStatusCode.Created, "create fixture device");
    deviceToken = Assert.Str(created.Body, "token");
    deviceId = Assert.Str(created.Body.GetProperty("device"), "id");
    deviceClient = new TestClient(server.BaseUrl) { Bearer = deviceToken };
}

async Task<string> MakeClipAsync(string name, string id, bool idTag = true, string video = "libx264", string audio = "aac",
    string title = "Main Monitor", string monitors = "Main Monitor", string? comment = null, int width = 320, int height = 240,
    double seconds = 1.5, string? outDir = null)
{
    string outPath = Path.Combine(outDir ?? sampleDir, name + ".mkv");
    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
    var args = new List<string>
    {
        "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
        "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=30",
        "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
        "-t", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-map", "0:v:0", "-map", "1:a:0"
    };
    if (video == "libx264") args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "30"]);
    else if (video == "mpeg4") args.AddRange(["-c:v", "mpeg4", "-q:v", "4", "-pix_fmt", "yuv420p"]);
    else args.AddRange(["-c:v", video]);
    if (audio == "aac") args.AddRange(["-c:a", "aac", "-b:a", "96k", "-ac", "2"]);
    else if (audio == "libopus") args.AddRange(["-c:a", "libopus", "-b:a", "64k", "-ac", "2"]);
    else args.AddRange(["-c:a", audio]);
    args.AddRange([
        "-metadata", "title=" + title,
        "-metadata", "CLIPSTUDIO_DURATION=" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-metadata", "CLIPSTUDIO_MODE=replay",
        "-metadata", "CLIPSTUDIO_SOURCE=clipstudio",
        "-metadata", "CLIPSTUDIO_MONITORS=" + monitors,
        "-metadata", "CLIPSTUDIO_ENCODER=" + video,
        "-metadata:s:v:0", "title=Main Monitor",
        "-metadata:s:a:0", "title=Mix"
    ]);
    if (idTag) args.AddRange(["-metadata", "CLIPSTUDIO_ID=" + id]);
    if (comment != null) args.AddRange(["-metadata", "comment=" + comment]);
    args.AddRange(["-f", "matroska", outPath]);
    var result = await FfmpegRunner.RunAsync(TestEnv.FfmpegPath, args, TimeSpan.FromSeconds(60));
    if (!result.Success || !File.Exists(outPath)) throw new Exception("Could not generate test MKV: " + result.StandardError);
    return outPath;
}

async Task<(HttpStatusCode Status, JsonElement Body, string Raw)> UploadAsync(TestClient client, string file, string? xClipId = null, string? clientSha = null, bool useBearer = true)
{
    await using var fs = File.OpenRead(file);
    var content = new StreamContent(fs);
    content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
    var headers = new Dictionary<string, string> { ["X-File-Name"] = Path.GetFileName(file) };
    if (xClipId != null) headers["X-Clip-Id"] = xClipId;
    if (clientSha != null) headers["X-Client-Sha256"] = clientSha;
    var res = await client.SendAsync(HttpMethod.Post, "/api/v1/clips", content: content, headers: headers, useBearer: useBearer);
    return (res.Status, res.Body, res.Raw);
}

async Task<JsonElement> WaitForAsync(TestClient client, string path, Func<JsonElement, bool> done, int timeoutSec, string what)
{
    var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
    JsonElement last = default;
    string raw = "";
    while (DateTime.UtcNow < deadline)
    {
        var res = await client.SendAsync(HttpMethod.Get, path);
        last = res.Body;
        raw = res.Raw;
        if (res.Status == HttpStatusCode.OK && last.ValueKind == JsonValueKind.Object && done(last)) return last;
        if (res.Status == HttpStatusCode.OK && last.ValueKind == JsonValueKind.Object && Assert.Has(last, "state") && Assert.Str(last, "state") == "failed")
            throw new Exception($"{what} failed: {last}");
        await Task.Delay(300);
    }
    throw new TimeoutException($"{what} timed out; last response: {raw}");
}

JsonElement[] ClipsOf(JsonElement listBody)
{
    Assert.True(listBody.TryGetProperty("clips", out var clips) && clips.ValueKind == JsonValueKind.Array, "clips array missing");
    return clips.EnumerateArray().ToArray();
}

string RandomId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

string ProxyOutFile(string clipId, int version, int vt = 0, int at = 0) => Path.Combine(server!.AppDir, "proxies", $"{clipId}_v{vt}_a{at}_{version}.mp4");

string DbProxyEncoder(string clipId, int vt = 0, int at = 0)
{
    using var conn = new SqliteConnection($"Data Source={Path.Combine(server!.AppDir, "db", "cloud.db")}");
    conn.Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT state, encoder FROM proxies WHERE clip_id=@id AND video_track=@vt AND audio_track=@at;";
    cmd.Parameters.AddWithValue("@id", clipId);
    cmd.Parameters.AddWithValue("@vt", vt);
    cmd.Parameters.AddWithValue("@at", at);
    using var r = cmd.ExecuteReader();
    return r.Read() ? (r.IsDBNull(0) ? "" : r.GetString(0)) + "|" + (r.IsDBNull(1) ? "" : r.GetString(1)) : "missing";
}

void ExecSql(string sql)
{
    using var conn = new SqliteConnection($"Data Source={Path.Combine(server!.AppDir, "db", "cloud.db")}");
    conn.Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
}

var results = new List<(string Name, bool Ok, string? Error, double Seconds)>();

async Task Run(string name, Func<Task> body)
{
    var sw = Stopwatch.StartNew();
    try
    {
        await body();
        results.Add((name, true, null, sw.Elapsed.TotalSeconds));
        Console.WriteLine($"[OK]   {name} ({sw.Elapsed.TotalSeconds:0.0}s)");
    }
    catch (Exception ex)
    {
        results.Add((name, false, ex.Message, sw.Elapsed.TotalSeconds));
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        if (Environment.GetEnvironmentVariable("CLIPSTUDIO_TEST_VERBOSE") == "1")
        {
            Console.WriteLine(ex.ToString());
            if (server != null) Console.WriteLine("--- server log ---\n" + server.LogText + "\n------------------");
        }
    }
}

await Run("bootstrap requires a strong admin password", async () =>
{
    var (code1, logs1) = await TestServer.RunExpectingExitAsync(null, Path.Combine(work, "bad1"));
    Assert.True(code1 != 0, $"server without admin password should exit non-zero (got {code1})");
    Assert.True(logs1.Contains("CLIPSTUDIO__ADMIN_PASSWORD"), "startup error should mention CLIPSTUDIO__ADMIN_PASSWORD: " + logs1);
    var (code2, logs2) = await TestServer.RunExpectingExitAsync("short", Path.Combine(work, "bad2"));
    Assert.True(code2 != 0, $"short admin password should be rejected (got {code2})");
    Assert.True(logs2.Contains("at least 12"), "startup error should mention the minimum password length: " + logs2);
    var (code3, logs3) = await TestServer.RunExpectingExitAsync("change-me-to-a-long-random-password", Path.Combine(work, "bad3"));
    Assert.True(code3 != 0, $"placeholder admin password should be rejected (got {code3})");
    Assert.True(logs3.Contains("placeholder"), "startup error should mention the placeholder password: " + logs3);
});

await Run("health, admin login, CSRF and device tokens", async () =>
{
    await EnsureFixtureAsync();
    using var anon = new TestClient(server!.BaseUrl);
    var health = await anon.SendAsync(HttpMethod.Get, "/api/v1/health");
    Assert.Eq(health.Status, HttpStatusCode.OK, "health");
    Assert.Eq(Assert.Str(health.Body, "status"), "ok", "health.status");
    Assert.Eq(Assert.Str(health.Body, "instanceName"), "Test Cloud", "health.instanceName");
    Assert.True(Assert.Str(health.Body, "version").Length > 0, "health.version present");
    Assert.True(Assert.Has(health.Body, "storage"), "health.storage present");
    Assert.True(Assert.Has(health.Body, "clips"), "health.clips present");
    Assert.Eq((await anon.SendAsync(HttpMethod.Get, "/api/v1/me")).Status, HttpStatusCode.Unauthorized, "me without cookie");
    Assert.Eq((await anon.SendAsync(HttpMethod.Get, "/api/v1/devices")).Status, HttpStatusCode.Unauthorized, "devices without cookie");
    Assert.Eq((await anon.SendAsync(HttpMethod.Get, "/api/v1/clips")).Status, HttpStatusCode.Unauthorized, "clips without auth");
    Assert.Eq((await anon.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = "wrong-password" })).Status, HttpStatusCode.Unauthorized, "wrong login");

    using var adminClient = new TestClient(server.BaseUrl);
    await adminClient.LoginAsync("admin", adminPassword);
    var me = await adminClient.SendAsync(HttpMethod.Get, "/api/v1/me");
    Assert.Eq(me.Status, HttpStatusCode.OK, "me");
    Assert.Eq(Assert.Str(me.Body, "username"), "admin", "me.username");
    Assert.True(Assert.Str(me.Body, "csrf").Length >= 20, "me.csrf present");

    var noCsrf = await adminClient.SendAsync(HttpMethod.Post, "/api/v1/devices", json: new { name = "NoCsrf" });
    Assert.Eq(noCsrf.Status, HttpStatusCode.Forbidden, "device POST without CSRF must be rejected");
    Assert.Eq(Assert.Str(noCsrf.Body, "error"), "csrf", "csrf error code");

    var created = await adminClient.SendAsync(HttpMethod.Post, "/api/v1/devices", json: new { name = "Second PC" }, csrf: true);
    Assert.Eq(created.Status, HttpStatusCode.Created, "create second device");
    string token = Assert.Str(created.Body, "token");
    Assert.True(token.StartsWith("csd_"), "device token prefix");
    Assert.Eq(token.Length, 4 + 43, "device token length");
    string secondId = Assert.Str(created.Body.GetProperty("device"), "id");

    var list = await adminClient.SendAsync(HttpMethod.Get, "/api/v1/devices");
    Assert.Eq(list.Status, HttpStatusCode.OK, "device list");
    Assert.True(!list.Raw.Contains(token), "device list must never contain the full token");
    Assert.True(list.Raw.Contains("csd_") && list.Raw.Contains("tokenPrefix"), "device list exposes only the token prefix");
    Assert.True(list.Body.EnumerateArray().Any(d => Assert.Str(d, "name") == "Test PC"), "fixture device listed");

    var rename = await adminClient.SendAsync(HttpMethod.Patch, $"/api/v1/devices/{secondId}", json: new { name = "Laptop" }, csrf: true);
    Assert.Eq(rename.Status, HttpStatusCode.OK, "rename device");
    Assert.Eq(Assert.Str(rename.Body, "name"), "Laptop", "renamed device");

    var revoked = await adminClient.SendAsync(HttpMethod.Delete, $"/api/v1/devices/{secondId}", csrf: true);
    Assert.Eq(revoked.Status, HttpStatusCode.NoContent, "revoke device");
    using var revokedClient = new TestClient(server.BaseUrl) { Bearer = token };
    Assert.Eq((await revokedClient.SendAsync(HttpMethod.Get, "/api/v1/clips")).Status, HttpStatusCode.Unauthorized, "revoked device token must not work");
    Assert.Eq((await deviceClient!.SendAsync(HttpMethod.Get, "/api/v1/clips")).Status, HttpStatusCode.OK, "active device token works");
});

await Run("upload pipeline: validation, idempotency, versioning, fallback ID", async () =>
{
    await EnsureFixtureAsync();
    clipAId = RandomId();
    string fileA = await MakeClipAsync("clipA", clipAId);
    string shaA = await TestJson.Sha256Async(fileA);
    clipAOriginalSha = shaA;

    Assert.Eq((await UploadAsync(deviceClient!, fileA, useBearer: false)).Status, HttpStatusCode.Unauthorized, "upload without token");
    var mismatch = await UploadAsync(deviceClient!, fileA, clientSha: new string('0', 64));
    Assert.Eq(mismatch.Status, HttpStatusCode.BadRequest, "sha mismatch status");
    Assert.Eq(Assert.Str(mismatch.Body, "error"), "sha_mismatch", "sha mismatch code");

    string junk = Path.Combine(sampleDir, "junk.mkv");
    await File.WriteAllBytesAsync(junk, RandomNumberGenerator.GetBytes(20000));
    var bad = await UploadAsync(deviceClient!, junk, xClipId: RandomId());
    Assert.Eq(bad.Status, HttpStatusCode.BadRequest, "invalid media status");
    Assert.Eq(Assert.Str(bad.Body, "error"), "invalid_media", "invalid media code");

    var up = await UploadAsync(deviceClient!, fileA, clientSha: shaA);
    Assert.Eq(up.Status, HttpStatusCode.Created, "first upload");
    var clip = up.Body;
    Assert.Eq(Assert.Str(clip, "id"), clipAId, "clip id");
    Assert.Eq(Assert.Str(clip, "title"), "Main Monitor", "raw title from tag");
    Assert.Eq(Assert.Str(clip, "displayTitle"), "Untitled", "auto title displayed as Untitled");
    Assert.Eq(Assert.Str(clip, "monitors"), "Main Monitor", "monitors");
    Assert.Eq(Assert.Str(clip, "sha256"), shaA, "sha256");
    Assert.Eq(clip.GetProperty("version").GetInt32(), 1, "version");
    Assert.Eq(clip.GetProperty("videoTracks").GetInt32(), 1, "video tracks");
    Assert.Eq(clip.GetProperty("audioTracks").GetInt32(), 1, "audio tracks");
    Assert.Eq(Assert.Arr(clip, "audioTitles")[0], "Mix", "audio title");
    Assert.Eq(Assert.Str(clip, "videoCodec"), "h264", "video codec");
    Assert.Eq(Assert.Str(clip, "audioCodec"), "aac", "audio codec");
    Assert.Eq(Assert.Str(clip, "deviceName"), "Test PC", "device name snapshot");
    Assert.Eq(Assert.Str(clip, "deviceId"), deviceId, "device id");
    Assert.Eq(clip.GetProperty("sizeBytes").GetInt64(), new FileInfo(fileA).Length, "size bytes");
    Assert.True(Assert.Has(clip, "tags") && Assert.Str(clip.GetProperty("tags"), "CLIPSTUDIO_ID") == clipAId, "tags exposed in DTO");

    var dup = await UploadAsync(deviceClient!, fileA, clientSha: shaA);
    Assert.Eq(dup.Status, HttpStatusCode.OK, "idempotent re-upload status");
    Assert.Eq(dup.Body.GetProperty("version").GetInt32(), 1, "idempotent re-upload keeps version");

    clipAFileV2 = await MakeClipAsync("clipA-v2", clipAId, width: 352, height: 288, comment: "second version");
    string shaA2 = await TestJson.Sha256Async(clipAFileV2);
    Assert.True(shaA2 != shaA, "second version differs");
    var up2 = await UploadAsync(deviceClient!, clipAFileV2);
    Assert.Eq(up2.Status, HttpStatusCode.OK, "replace upload status");
    Assert.Eq(up2.Body.GetProperty("version").GetInt32(), 2, "replaced clip bumps version");
    Assert.Eq(Assert.Str(up2.Body, "sha256"), shaA2, "new sha after replace");
    Assert.Eq(up2.Body.GetProperty("width").GetInt32(), 352, "new width after replace");
    Assert.True(File.Exists(Path.Combine(server!.ClipsDir, clipAId, clipAId + ".mkv")), "clip committed under clips/<id>/<id>.mkv");
    Assert.True(!Directory.EnumerateFiles(Path.Combine(server.AppDir, "tmp")).Any(f => f.EndsWith(".part")), "no temp upload files left behind");

    clipFId = RandomId();
    string fileF = await MakeClipAsync("clipF", clipFId, idTag: false);
    var fb = await UploadAsync(deviceClient!, fileF, xClipId: clipFId);
    Assert.Eq(fb.Status, HttpStatusCode.Created, "upload using X-Clip-Id fallback");
    Assert.Eq(Assert.Str(fb.Body, "id"), clipFId, "fallback clip id");
});

await Run("list, cursor, ETag, Range streaming and HEAD", async () =>
{
    await EnsureFixtureAsync();
    var list = await admin!.SendAsync(HttpMethod.Get, "/api/v1/clips");
    Assert.Eq(list.Status, HttpStatusCode.OK, "list clips");
    var clips = ClipsOf(list.Body);
    Assert.True(clips.Any(c => Assert.Str(c, "id") == clipAId), "clip A listed");
    Assert.True(clips.Any(c => Assert.Str(c, "id") == clipFId), "fallback clip listed");
    string cursor = Assert.Str(list.Body, "cursor");
    Assert.True(cursor.Length > 10, "cursor returned");
    string etag = list.Response.Headers.ETag?.ToString() ?? "";
    Assert.True(etag.Length > 4, "ETag present");
    Assert.True(list.Response.Headers.TryGetValues("ETag", out _), "ETag header available");

    var cached = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips");
    var withTag = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips", headers: new Dictionary<string, string> { ["If-None-Match"] = etag });
    Assert.Eq(withTag.Status, HttpStatusCode.NotModified, "If-None-Match returns 304");

    var since = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips?since=" + Uri.EscapeDataString(cursor));
    Assert.Eq(since.Status, HttpStatusCode.OK, "incremental list");
    Assert.Eq(ClipsOf(since.Body).Length, 0, "no clips changed after cursor");
    Assert.Eq(since.Body.GetProperty("deleted").GetArrayLength(), 0, "no deletions after cursor");

    using var dev = new TestClient(server!.BaseUrl) { Bearer = deviceToken };
    var devList = await dev.SendAsync(HttpMethod.Get, "/api/v1/clips");
    Assert.Eq(devList.Status, HttpStatusCode.OK, "device list");
    Assert.True(ClipsOf(devList.Body).Any(c => Assert.Str(c, "id") == clipAId), "device list includes clip");

    var unknown = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips/" + RandomId());
    Assert.Eq(unknown.Status, HttpStatusCode.NotFound, "unknown clip 404");

    var filtered = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips?device=" + deviceId);
    Assert.True(ClipsOf(filtered.Body).All(c => Assert.Str(c, "deviceId") == deviceId), "device filter");
    Assert.True(ClipsOf(filtered.Body).Any(c => Assert.Str(c, "id") == clipAId), "device filter includes own clip");
    var none = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips?device=does-not-exist");
    Assert.Eq(ClipsOf(none.Body).Length, 0, "unknown device filter empty");

    string serverFile = Path.Combine(server.ClipsDir, clipAId, clipAId + ".mkv");
    byte[] diskBytes = await File.ReadAllBytesAsync(serverFile);
    var full = await dev.GetBytesAsync($"/api/v1/clips/{clipAId}/stream");
    Assert.Eq(full.Status, HttpStatusCode.OK, "full stream");
    Assert.True(full.Bytes.SequenceEqual(diskBytes), "stream bytes equal file on disk");
    Assert.Eq(full.Response.Content.Headers.ContentType?.MediaType, "video/x-matroska", "stream content type");
    Assert.True(string.Equals(full.Response.Headers.ETag?.Tag, "\"" + Assert.Str((await admin.SendAsync(HttpMethod.Get, "/api/v1/clips/" + clipAId)).Body, "sha256") + "\"", StringComparison.OrdinalIgnoreCase), "stream ETag equals sha256");

    var range = await dev.GetBytesAsync($"/api/v1/clips/{clipAId}/stream", new Dictionary<string, string> { ["Range"] = "bytes=0-99" });
    Assert.Eq(range.Status, HttpStatusCode.PartialContent, "range request returns 206");
    Assert.Eq(range.Bytes.Length, 100, "range length");
    Assert.True(range.Bytes.SequenceEqual(diskBytes.Take(100)), "range bytes match");
    Assert.Eq(range.Response.Content.Headers.ContentRange?.ToString(), $"bytes 0-99/{diskBytes.Length}", "Content-Range");

    using var headReq = new HttpRequestMessage(HttpMethod.Head, $"/api/v1/clips/{clipAId}/stream");
    headReq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + deviceToken);
    using var headRes = await dev.Http.SendAsync(headReq);
    Assert.Eq(headRes.StatusCode, HttpStatusCode.OK, "HEAD stream");
    Assert.Eq(headRes.Content.Headers.ContentLength, (long)diskBytes.Length, "HEAD content length");
    Assert.True(headRes.Headers.AcceptRanges.Contains("bytes"), "Accept-Ranges bytes");
    _ = cached;
});

await Run("rename retags the MKV (admin cookie + device bearer)", async () =>
{
    await EnsureFixtureAsync();
    string oldUpdate = Assert.Str((await admin!.SendAsync(HttpMethod.Get, "/api/v1/clips/" + clipAId)).Body, "updatedAt");

    var noCsrf = await admin.SendAsync(HttpMethod.Patch, $"/api/v1/clips/{clipAId}", json: new { title = "My Highlight" });
    Assert.Eq(noCsrf.Status, HttpStatusCode.Forbidden, "PATCH without CSRF must be rejected");

    var patch = await admin.SendAsync(HttpMethod.Patch, $"/api/v1/clips/{clipAId}", json: new { title = "My Highlight" }, csrf: true);
    Assert.Eq(patch.Status, HttpStatusCode.OK, "PATCH title");
    Assert.Eq(Assert.Str(patch.Body, "title"), "My Highlight", "DB title updated immediately");
    Assert.True(patch.Body.GetProperty("pendingRetag").GetBoolean(), "pendingRetag set while job runs");

    var done = await WaitForAsync(admin, "/api/v1/clips/" + clipAId, c => !c.GetProperty("pendingRetag").GetBoolean(), 40, "retag job");
    Assert.Eq(Assert.Str(done, "displayTitle"), "My Highlight", "display title after retag");
    Assert.True(string.CompareOrdinal(Assert.Str(done, "updatedAt"), oldUpdate) > 0, "updatedAt moved forward");
    string newSha = Assert.Str(done, "sha256");
    Assert.True(newSha != clipAOriginalSha, "sha256 changes after retag");

    string serverFile = Path.Combine(server!.ClipsDir, clipAId, clipAId + ".mkv");
    var probed = await MkvProbe.ProbeAsync(TestEnv.FfprobePath, serverFile);
    Assert.True(probed != null, "retagged MKV is probeable");
    Assert.Eq(probed!.Title, "My Highlight", "title tag in MKV");
    Assert.Eq(probed.VideoTracks, 1, "video track kept");
    Assert.Eq(probed.AudioTracks, 1, "audio track kept");
    Assert.True(probed.ExtraJson.Contains("CLIPSTUDIO_TITLE") && probed.ExtraJson.Contains("My Highlight"), "CLIPSTUDIO_TITLE tag written");
    Assert.Eq(await TestJson.Sha256Async(serverFile), newSha, "sha256 updated to new file hash");
    Assert.Eq(done.GetProperty("version").GetInt32(), 2, "retag keeps version");

    var devPatch = await deviceClient!.SendAsync(HttpMethod.Patch, $"/api/v1/clips/{clipAId}", json: new { title = "Device Named" });
    Assert.Eq(devPatch.Status, HttpStatusCode.OK, "device bearer PATCH (no CSRF)");
    var done2 = await WaitForAsync(admin, "/api/v1/clips/" + clipAId, c => !c.GetProperty("pendingRetag").GetBoolean() && Assert.Str(c, "title") == "Device Named", 40, "device retag");
    Assert.Eq(Assert.Str(done2, "displayTitle"), "Device Named", "device renamed title");
    var probed2 = await MkvProbe.ProbeAsync(TestEnv.FfprobePath, serverFile);
    Assert.Eq(probed2!.Title, "Device Named", "MKV title after device rename");

    Assert.Eq((await admin.SendAsync(HttpMethod.Patch, $"/api/v1/clips/{clipAId}", json: new { title = "   " }, csrf: true)).Status, HttpStatusCode.BadRequest, "empty title rejected");
    Assert.Eq((await admin.SendAsync(HttpMethod.Patch, $"/api/v1/clips/{RandomId()}", json: new { title = "X" }, csrf: true)).Status, HttpStatusCode.NotFound, "rename unknown clip");
    clipAOriginalSha = newSha;
});

await Run("thumbnail + browser proxy (copy remux and CPU transcode fallback)", async () =>
{
    await EnsureFixtureAsync();
    var thumb = await admin!.GetBytesAsync($"/api/v1/clips/{clipAId}/thumb");
    Assert.Eq(thumb.Status, HttpStatusCode.OK, "thumbnail");
    Assert.Eq(thumb.Response.Content.Headers.ContentType?.MediaType, "image/jpeg", "thumbnail type");
    Assert.True(thumb.Bytes.Length > 500 && thumb.Bytes[0] == 0xFF && thumb.Bytes[1] == 0xD8, "thumbnail is a JPEG");
    Assert.True((thumb.Response.Headers.CacheControl?.ToString() ?? "").Contains("max-age=86400"), "thumbnail cache-control");
    var withThumb = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips/" + clipAId);
    Assert.True(withThumb.Body.GetProperty("hasThumb").GetBoolean(), "hasThumb true after generating");

    var first = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipAId}/proxy?vt=0&at=0");
    Assert.True(first.Status == HttpStatusCode.Accepted || first.Status == HttpStatusCode.OK, "proxy request accepted");
    if (first.Status == HttpStatusCode.Accepted) Assert.Eq(Assert.Str(first.Body, "state"), "queued", "proxy queued");
    var ready = await WaitForAsync(admin, $"/api/v1/clips/{clipAId}/proxy?vt=0&at=0&status=1", b => Assert.Str(b, "state") == "ready", 60, "copy proxy");
    Assert.Eq(ready.GetProperty("progress").GetDouble(), 100.0, "proxy progress 100");
    Assert.Eq(DbProxyEncoder(clipAId), "ready|copy", "H.264/AAC clip uses stream-copy proxy");

    var proxy = await admin.GetBytesAsync($"/api/v1/clips/{clipAId}/proxy?vt=0&at=0");
    Assert.Eq(proxy.Status, HttpStatusCode.OK, "proxy download");
    Assert.Eq(proxy.Response.Content.Headers.ContentType?.MediaType, "video/mp4", "proxy type");
    Assert.True(proxy.Bytes.Length > 1000, "proxy file not empty");
    var proxyRange = await admin.GetBytesAsync($"/api/v1/clips/{clipAId}/proxy?vt=0&at=0", new Dictionary<string, string> { ["Range"] = "bytes=0-1" });
    Assert.Eq(proxyRange.Status, HttpStatusCode.PartialContent, "proxy range supported");

    // Transcode path: MPEG-4 video + Opus audio cannot be stream-copied into a browser MP4 -> libx264 + AAC.
    using var dev = new TestClient(server!.BaseUrl) { Bearer = deviceToken };
    string clipTId = RandomId();
    string fileT = await MakeClipAsync("clipT", clipTId, video: "mpeg4", audio: "libopus", seconds: 1.0, width: 256, height: 144);
    var upT = await UploadAsync(dev, fileT);
    Assert.Eq(upT.Status, HttpStatusCode.Created, "transcode clip uploaded");
    var reqT = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipTId}/proxy?vt=0");
    Assert.Eq(reqT.Status, HttpStatusCode.Accepted, "transcode proxy queued");
    await WaitForAsync(admin, $"/api/v1/clips/{clipTId}/proxy?vt=0&status=1", b => Assert.Str(b, "state") == "ready", 90, "CPU transcode proxy");
    Assert.Eq(DbProxyEncoder(clipTId), "ready|libx264", "transcode fallback uses libx264");
    var outPath = ProxyOutFile(clipTId, 1);
    Assert.True(File.Exists(outPath), "proxy output file exists");
    var outProbe = await MkvProbe.ProbeAsync(TestEnv.FfprobePath, outPath);
    Assert.True(outProbe != null, "proxy probeable");
    Assert.Eq(outProbe!.VideoCodec, "h264", "proxy video codec");
    Assert.Eq(outProbe.AudioCodec, "aac", "proxy audio codec");
    Assert.True(outProbe.Width <= 256 && outProbe.Height <= 144, "proxy keeps source dimensions when below max height");

    Assert.Eq((await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{RandomId()}/proxy?vt=0")).Status, HttpStatusCode.NotFound, "proxy for unknown clip");
    Assert.Eq((await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipTId}/thumb?format=bad")).Status, HttpStatusCode.OK, "thumb still works");
});

await Run("delete, tombstone, restore, trash purge and share revocation", async () =>
{
    await EnsureFixtureAsync();
    string clipD = RandomId();
    string fileD = await MakeClipAsync("clipD", clipD);
    var upD = await UploadAsync(deviceClient!, fileD);
    Assert.Eq(upD.Status, HttpStatusCode.Created, "upload clip D");
    byte[] bytesD = await File.ReadAllBytesAsync(fileD);

    var share = await admin!.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipD}/shares", json: new { pin = "432100" }, csrf: true);
    Assert.Eq(share.Status, HttpStatusCode.Created, "create share for clip D");
    string shareToken = Assert.Str(share.Body, "url").Split("/s/")[1];
    using var pub = new TestClient(server!.BaseUrl);
    Assert.Eq((await pub.SendAsync(HttpMethod.Get, $"/s/{shareToken}/meta")).Status, HttpStatusCode.Unauthorized, "PIN share locked before delete");

    var del = await deviceClient!.SendAsync(HttpMethod.Delete, $"/api/v1/clips/{clipD}");
    Assert.Eq(del.Status, HttpStatusCode.NoContent, "device bearer DELETE");
    Assert.Eq((await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipD}")).Status, HttpStatusCode.Gone, "deleted clip returns 410");
    var tomb = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipD}?includeDeleted=1");
    Assert.Eq(tomb.Status, HttpStatusCode.OK, "admin includeDeleted returns tombstone");
    Assert.True(tomb.Body.GetProperty("deletedAt").ValueKind == JsonValueKind.String, "tombstone has deletedAt");
    Assert.Eq((await admin.GetBytesAsync($"/api/v1/clips/{clipD}/stream")).Status, HttpStatusCode.NotFound, "stream of deleted clip");
    Assert.Eq((await devOrDevice().SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipD}")).Status, HttpStatusCode.Gone, "device gets 410 for tombstone");
    var list = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips");
    Assert.True(list.Body.GetProperty("deleted").EnumerateArray().Any(d => Assert.Str(d, "id") == clipD), "tombstone in list.deleted");
    Assert.True(!ClipsOf(list.Body).Any(c => Assert.Str(c, "id") == clipD), "tombstone not in list.clips");

    Assert.Eq((await pub.SendAsync(HttpMethod.Get, $"/s/{shareToken}/meta")).Status, HttpStatusCode.Gone, "share of deleted clip is gone");
    var shares = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipD}/shares");
    var sd = shares.Body.EnumerateArray().First(s => Assert.Str(s, "id") == Assert.Str(share.Body, "id"));
    Assert.Eq(Assert.Str(sd, "status"), "revoked", "share revoked on delete");
    Assert.True(Directory.Exists(Path.Combine(server.ClipsDir, ".trash", clipD)), "clip directory moved to .trash");

    Assert.Eq((await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipD}/restore")).Status, HttpStatusCode.Forbidden, "restore requires CSRF");
    var restore = await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipD}/restore", csrf: true);
    Assert.Eq(restore.Status, HttpStatusCode.OK, "restore clip");
    Assert.True(restore.Body.GetProperty("deletedAt").ValueKind == JsonValueKind.Null, "deletedAt cleared by restore");
    var restoredStream = await admin.GetBytesAsync($"/api/v1/clips/{clipD}/stream");
    Assert.Eq(restoredStream.Status, HttpStatusCode.OK, "restored clip streams again");
    Assert.True(restoredStream.Bytes.SequenceEqual(bytesD), "restored clip bytes intact");
    Assert.Eq((await admin.GetBytesAsync($"/api/v1/clips/{clipD}/thumb")).Status, HttpStatusCode.OK, "thumbnail regenerated after restore");
    Assert.Eq((await pub.SendAsync(HttpMethod.Get, $"/s/{shareToken}/meta")).Status, HttpStatusCode.Gone, "revoked share stays revoked after restore");

    Assert.Eq((await admin.SendAsync(HttpMethod.Delete, $"/api/v1/clips/{clipD}", csrf: true)).Status, HttpStatusCode.NoContent, "delete again");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/trash/empty")).Status, HttpStatusCode.Forbidden, "trash empty requires CSRF");
    var purged = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/trash/empty", csrf: true);
    Assert.Eq(purged.Status, HttpStatusCode.OK, "empty trash");
    Assert.True(purged.Body.GetProperty("purged").GetInt32() >= 1, "at least one clip purged");
    Assert.Eq((await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipD}")).Status, HttpStatusCode.Gone, "purged clip 410");
    var tomb2 = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipD}?includeDeleted=1");
    Assert.True(tomb2.Body.GetProperty("purgedAt").ValueKind == JsonValueKind.String, "purgedAt set");
    var restore2 = await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipD}/restore", csrf: true);
    Assert.Eq(restore2.Status, HttpStatusCode.Gone, "restore after purge returns 410");
    Assert.True(!Directory.Exists(Path.Combine(server.ClipsDir, ".trash", clipD)), "trash directory removed");
});

TestClient devOrDevice() => new TestClient(server!.BaseUrl) { Bearer = deviceToken };

await Run("share links: expiry, PIN unlock, view-only routes, X revoke", async () =>
{
    await EnsureFixtureAsync();
    Assert.Eq((await admin!.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { expiresInDays = 7 })).Status, HttpStatusCode.Forbidden, "share create requires CSRF");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { expiresInDays = 0 }, csrf: true)).Status, HttpStatusCode.BadRequest, "expiry 0 rejected");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { pin = "12" }, csrf: true)).Status, HttpStatusCode.BadRequest, "short PIN rejected");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { pin = "12345" }, csrf: true)).Status, HttpStatusCode.BadRequest, "5-character PIN rejected (6-8 required)");

    var s1 = await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { expiresInDays = 7 }, csrf: true);
    Assert.Eq(s1.Status, HttpStatusCode.Created, "create share 1");
    string url1 = Assert.Str(s1.Body, "url");
    string shareId1 = Assert.Str(s1.Body, "id");
    Assert.True(url1.StartsWith(server!.BaseUrl + "/s/css_"), "share URL uses base URL and token prefix: " + url1);
    Assert.True(!s1.Body.GetProperty("hasPin").GetBoolean(), "share 1 has no PIN");
    var exp1 = DateTimeOffset.Parse(Assert.Str(s1.Body, "expiresAt"));
    Assert.True(Math.Abs((exp1 - DateTimeOffset.UtcNow.AddDays(7)).TotalMinutes) < 5, "share 1 expires in 7 days");
    string token1 = url1.Split("/s/")[1];

    var adminShares = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipAId}/shares");
    var entry1 = adminShares.Body.EnumerateArray().First(s => Assert.Str(s, "id") == shareId1);
    Assert.Eq(Assert.Str(entry1, "url"), url1, "share list returns the full URL again");
    Assert.Eq(Assert.Str(entry1, "status"), "active", "share 1 active");

    using var pub1 = new TestClient(server.BaseUrl);
    var meta = await pub1.SendAsync(HttpMethod.Get, $"/s/{token1}/meta");
    Assert.Eq(meta.Status, HttpStatusCode.OK, "public share meta");
    Assert.Eq(Assert.Str(meta.Body, "displayTitle"), "Device Named", "share meta title");
    Assert.True(Assert.Str(meta.Body, "watermark").Length > 0, "share meta watermark");
    Assert.True(!meta.Raw.Contains(clipAId), "share meta does not expose the clip id");
    Assert.True(!meta.Raw.Contains(clipAOriginalSha), "share meta does not expose sha256");

    var shareThumb = await pub1.GetBytesAsync($"/s/{token1}/thumb");
    Assert.Eq(shareThumb.Status, HttpStatusCode.OK, "share thumbnail");
    Assert.Eq(shareThumb.Response.Content.Headers.ContentType?.MediaType, "image/jpeg", "share thumbnail type");

    var shareProxyStatus = await WaitForAsync(pub1, $"/s/{token1}/proxy?vt=0&status=1", b => Assert.Str(b, "state") == "ready", 45, "share proxy");
    Assert.Eq(Assert.Str(shareProxyStatus, "state"), "ready", "share proxy ready");
    var shareProxy = await pub1.GetBytesAsync($"/s/{token1}/proxy?vt=0");
    Assert.Eq(shareProxy.Status, HttpStatusCode.OK, "share proxy streams MP4");
    Assert.Eq(shareProxy.Response.Content.Headers.ContentType?.MediaType, "video/mp4", "share proxy type");
    Assert.Eq((await pub1.SendAsync(HttpMethod.Get, $"/s/{token1}/stream")).Status, HttpStatusCode.NotFound, "shares have no original stream route");
    Assert.Eq((await pub1.SendAsync(HttpMethod.Get, $"/s/{token1}/download")).Status, HttpStatusCode.NotFound, "shares have no download route");
    Assert.Eq((await pub1.SendAsync(HttpMethod.Get, "/s/not-a-real-token/meta")).Status, HttpStatusCode.Gone, "unknown share token gone");

    var s2 = await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { pin = "246802" }, csrf: true);
    Assert.Eq(s2.Status, HttpStatusCode.Created, "create PIN share");
    string token2 = Assert.Str(s2.Body, "url").Split("/s/")[1];
    string shareId2 = Assert.Str(s2.Body, "id");
    Assert.True(s2.Body.GetProperty("hasPin").GetBoolean(), "PIN share hasPin");
    Assert.True(!Assert.Has(s2.Body, "expiresAt") || s2.Body.GetProperty("expiresAt").ValueKind == JsonValueKind.Null, "PIN share never expires");

    using var pub2 = new TestClient(server.BaseUrl);
    var locked = await pub2.SendAsync(HttpMethod.Get, $"/s/{token2}/meta");
    Assert.Eq(locked.Status, HttpStatusCode.Unauthorized, "PIN share meta locked");
    Assert.Eq(Assert.Str(locked.Body, "error"), "pin_required", "pin_required code");
    Assert.Eq((await pub2.GetBytesAsync($"/s/{token2}/thumb")).Status, HttpStatusCode.Unauthorized, "PIN share thumb locked");
    Assert.Eq((await pub2.GetBytesAsync($"/s/{token2}/proxy?vt=0&status=1")).Status, HttpStatusCode.Unauthorized, "PIN share proxy locked");
    var wrong = await pub2.SendAsync(HttpMethod.Post, $"/s/{token2}/unlock", json: new { pin = "000000" });
    Assert.Eq(wrong.Status, HttpStatusCode.Unauthorized, "wrong PIN rejected");
    Assert.Eq(Assert.Str(wrong.Body, "error"), "invalid_pin", "invalid_pin code");
    var unlock = await pub2.SendAsync(HttpMethod.Post, $"/s/{token2}/unlock", json: new { pin = "246802" });
    Assert.Eq(unlock.Status, HttpStatusCode.OK, "correct PIN unlocks");
    Assert.Eq((await pub2.SendAsync(HttpMethod.Get, $"/s/{token2}/meta")).Status, HttpStatusCode.OK, "PIN share meta after unlock");
    Assert.Eq((await pub2.GetBytesAsync($"/s/{token2}/thumb")).Status, HttpStatusCode.OK, "PIN share thumb after unlock");

    var list2 = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipAId}/shares");
    var entry2 = list2.Body.EnumerateArray().First(s => Assert.Str(s, "id") == shareId2);
    Assert.True(entry2.GetProperty("viewCount").GetInt32() >= 1, "view count incremented");
    Assert.True(entry2.GetProperty("lastViewAt").ValueKind == JsonValueKind.String, "lastViewAt recorded");

    // Expiry: force share 3 into the past and verify it is rejected and listed as expired.
    var s3 = await admin.SendAsync(HttpMethod.Post, $"/api/v1/clips/{clipAId}/shares", json: new { expiresInDays = 1 }, csrf: true);
    Assert.Eq(s3.Status, HttpStatusCode.Created, "create expiring share");
    string token3 = Assert.Str(s3.Body, "url").Split("/s/")[1];
    string shareId3 = Assert.Str(s3.Body, "id");
    ExecSql($"UPDATE share_links SET expires_at='2000-01-01T00:00:00.0000000Z' WHERE id='{shareId3}';");
    Assert.Eq((await pub1.SendAsync(HttpMethod.Get, $"/s/{token3}/meta")).Status, HttpStatusCode.Gone, "expired share returns 410");
    var list3 = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipAId}/shares");
    Assert.Eq(Assert.Str(list3.Body.EnumerateArray().First(s => Assert.Str(s, "id") == shareId3), "status"), "expired", "expired share status");

    Assert.Eq((await admin.SendAsync(HttpMethod.Delete, $"/api/v1/clips/{clipAId}/shares/{shareId1}")).Status, HttpStatusCode.Forbidden, "revoke requires CSRF");
    Assert.Eq((await admin.SendAsync(HttpMethod.Delete, $"/api/v1/clips/{clipAId}/shares/{shareId1}", csrf: true)).Status, HttpStatusCode.NoContent, "revoke share via X");
    Assert.Eq((await pub1.SendAsync(HttpMethod.Get, $"/s/{token1}/meta")).Status, HttpStatusCode.Gone, "revoked share returns 410");
    var afterRevoke = await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipAId}/shares");
    Assert.Eq(Assert.Str(afterRevoke.Body.EnumerateArray().First(s => Assert.Str(s, "id") == shareId1), "status"), "revoked", "revoked share status");
    Assert.Eq((await admin.SendAsync(HttpMethod.Delete, $"/api/v1/clips/{clipAId}/shares/{shareId2}", csrf: true)).Status, HttpStatusCode.NoContent, "revoke PIN share");
});

await Run("storage, cache clearing, reindex and admin account", async () =>
{
    await EnsureFixtureAsync();
    Assert.Eq((await new TestClient(server!.BaseUrl).SendAsync(HttpMethod.Get, "/api/v1/admin/storage")).Status, HttpStatusCode.Unauthorized, "storage requires login");
    var st = await admin!.SendAsync(HttpMethod.Get, "/api/v1/admin/storage");
    Assert.Eq(st.Status, HttpStatusCode.OK, "storage stats");
    Assert.True(st.Body.GetProperty("clipsBytes").GetInt64() > 0, "clips bytes > 0");
    Assert.True(st.Body.GetProperty("dbBytes").GetInt64() > 0, "db bytes > 0");
    Assert.True(st.Body.GetProperty("clipsFreeBytes").GetInt64() > 0, "free clips bytes > 0");
    Assert.True(st.Body.GetProperty("appFreeBytes").GetInt64() > 0, "free app bytes > 0");
    Assert.True(st.Body.GetProperty("clipsCount").GetInt32() >= 2, "active clip count");
    Assert.True(st.Body.GetProperty("proxiesBytes").GetInt64() > 0, "proxy cache has data before clearing");

    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/cache/clear", json: new { what = "proxies" })).Status, HttpStatusCode.Forbidden, "cache clear requires CSRF");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/cache/clear", json: new { what = "bogus" }, csrf: true)).Status, HttpStatusCode.BadRequest, "invalid cache target rejected");
    var clearP = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/cache/clear", json: new { what = "proxies" }, csrf: true);
    Assert.Eq(clearP.Status, HttpStatusCode.OK, "clear proxy cache");
    Assert.True(clearP.Body.GetProperty("bytesFreed").GetInt64() > 0, "proxy bytes freed");
    Assert.Eq((await admin.SendAsync(HttpMethod.Get, $"/api/v1/clips/{clipAId}/proxy?vt=0&at=0")).Status, HttpStatusCode.Accepted, "proxy re-queued after cache clear");
    var clearT = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/cache/clear", json: new { what = "thumbs" }, csrf: true);
    Assert.Eq(clearT.Status, HttpStatusCode.OK, "clear thumbs");
    var regen = await admin.GetBytesAsync($"/api/v1/clips/{clipAId}/thumb");
    Assert.Eq(regen.Status, HttpStatusCode.OK, "thumbnail regenerated on demand after clear");

    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/reindex")).Status, HttpStatusCode.Forbidden, "reindex requires CSRF");
    var reindex = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/reindex", csrf: true);
    Assert.Eq(reindex.Status, HttpStatusCode.OK, "reindex");
    Assert.Eq(reindex.Body.GetProperty("added").GetInt32(), 0, "reindex adds nothing when DB is complete");
    Assert.True(reindex.Body.GetProperty("updated").GetInt32() >= 2, "reindex updates known clips");
    Assert.True(reindex.Body.GetProperty("indexed").GetInt32() >= 2, "reindexed count");
    var afterReindex = await admin.SendAsync(HttpMethod.Get, "/api/v1/clips");
    Assert.True(ClipsOf(afterReindex.Body).Any(c => Assert.Str(c, "id") == clipAId && Assert.Str(c, "title") == "Device Named"), "reindex keeps retagged title");

    // Admin password change + logout all sessions.
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/password", json: new { currentPassword = "wrong", newPassword = "New-Admin-Pass-67890" }, csrf: true)).Status, HttpStatusCode.Unauthorized, "wrong current password");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/password", json: new { currentPassword = adminPassword, newPassword = "short" }, csrf: true)).Status, HttpStatusCode.BadRequest, "weak new password rejected");
    Assert.Eq((await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/password", json: new { currentPassword = adminPassword, newPassword = "New-Admin-Pass-67890" }, csrf: true)).Status, HttpStatusCode.NoContent, "password changed");
    using (var oldLogin = new TestClient(server.BaseUrl))
        Assert.Eq((await oldLogin.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = adminPassword })).Status, HttpStatusCode.Unauthorized, "old password rejected");
    var revokeAll = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/sessions/revoke-all", csrf: true);
    Assert.Eq(revokeAll.Status, HttpStatusCode.NoContent, "logout all sessions");
    Assert.Eq((await admin.SendAsync(HttpMethod.Get, "/api/v1/me")).Status, HttpStatusCode.Unauthorized, "session invalid after revoke-all");
    await admin.LoginAsync("admin", "New-Admin-Pass-67890");
    Assert.Eq((await admin.SendAsync(HttpMethod.Get, "/api/v1/me")).Status, HttpStatusCode.OK, "login with new password works");
});

await Run("reindex rebuilds an empty database from MKV tags (auto transcode detection)", async () =>
{
    await EnsureFixtureAsync();
    string app2 = Path.Combine(work, "app2");
    await using var second = await TestServer.StartAsync(root: ParallelRoot(work, "second"), clipsDir: server!.ClipsDir, appDir: app2,
        adminPassword: "Second-Admin-Pass-12345", instanceName: "Rebuilt Cloud", transcode: "auto");
    Assert.True(second.LogText.Contains("NVENC", StringComparison.OrdinalIgnoreCase), "startup log reports NVENC detection result: " + second.LogText);
    using var admin2 = new TestClient(second.BaseUrl);
    await admin2.LoginAsync("admin", "Second-Admin-Pass-12345");
    var empty = await admin2.SendAsync(HttpMethod.Get, "/api/v1/clips");
    Assert.Eq(ClipsOf(empty.Body).Length, 0, "fresh appdata database starts empty");
    var reindex = await admin2.SendAsync(HttpMethod.Post, "/api/v1/admin/reindex", csrf: true);
    Assert.Eq(reindex.Status, HttpStatusCode.OK, "reindex on empty DB");
    Assert.True(reindex.Body.GetProperty("added").GetInt32() >= 2, "reindex adds clips from MKV folders");
    var list = await admin2.SendAsync(HttpMethod.Get, "/api/v1/clips");
    var rebuilt = ClipsOf(list.Body);
    Assert.True(rebuilt.Any(c => Assert.Str(c, "id") == clipAId && Assert.Str(c, "displayTitle") == "Device Named"), "rebuilt clip keeps retagged title from MKV");
    Assert.True(rebuilt.Any(c => Assert.Str(c, "id") == clipFId), "rebuilt fallback clip present");
    var stream = await admin2.GetBytesAsync($"/api/v1/clips/{clipAId}/stream");
    Assert.Eq(stream.Status, HttpStatusCode.OK, "rebuilt clip streams");
    Assert.True(stream.Bytes.Length > 1000, "rebuilt clip bytes served");
    var devices = await admin2.SendAsync(HttpMethod.Get, "/api/v1/devices");
    Assert.Eq(devices.Body.GetArrayLength(), 0, "devices/tokens are not part of the clip reindex");
});

await Run("proxy trust, Secure cookies, HSTS and request hardening", async () =>
{
    await EnsureFixtureAsync();
    const string currentPassword = "New-Admin-Pass-67890"; // changed by the admin test above
    // Loopback is a trusted proxy by default; X-Forwarded-Proto may be a comma-separated list.
    using var proxyClient = new TestClient(server!.BaseUrl);
    var httpsLogin = await proxyClient.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = currentPassword },
        headers: new Dictionary<string, string> { ["X-Forwarded-Proto"] = "https, http" });
    Assert.Eq(httpsLogin.Status, HttpStatusCode.OK, "login behind https proxy");
    string httpsCookie = string.Join("; ", httpsLogin.Response.Headers.TryGetValues("Set-Cookie", out var sc1) ? sc1 : []);
    Assert.True(httpsCookie.Contains("; secure", StringComparison.OrdinalIgnoreCase), "session cookie is Secure behind X-Forwarded-Proto: https, http: " + httpsCookie);
    Assert.True(httpsCookie.Contains("HttpOnly", StringComparison.OrdinalIgnoreCase) && httpsCookie.Contains("SameSite=Lax", StringComparison.OrdinalIgnoreCase), "cookie keeps HttpOnly + SameSite=Lax");
    Assert.True(httpsLogin.Response.Headers.TryGetValues("Strict-Transport-Security", out var hsts1) && hsts1.Any(), "HSTS header on https response");
    Assert.True(httpsLogin.Response.Headers.TryGetValues("Cache-Control", out var cc1) && cc1.Any(v => v.Contains("no-store", StringComparison.OrdinalIgnoreCase)), "API JSON response is no-store");

    // Plain HTTP (direct LAN access): no Secure cookie and no HSTS.
    using var plainClient = new TestClient(server.BaseUrl);
    var plainLogin = await plainClient.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = currentPassword },
        headers: new Dictionary<string, string> { ["X-Forwarded-Proto"] = "http" });
    Assert.Eq(plainLogin.Status, HttpStatusCode.OK, "plain HTTP login");
    string plainCookie = string.Join("; ", plainLogin.Response.Headers.TryGetValues("Set-Cookie", out var sc2) ? sc2 : []);
    Assert.True(!plainCookie.Contains("; secure", StringComparison.OrdinalIgnoreCase), "no Secure cookie over plain HTTP");
    Assert.True(!(plainLogin.Response.Headers.TryGetValues("Strict-Transport-Security", out _)), "no HSTS over plain HTTP");

    // CF-Visitor fallback when the proxy does not forward X-Forwarded-Proto.
    using var cfClient = new TestClient(server.BaseUrl);
    var cfLogin = await cfClient.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = currentPassword },
        headers: new Dictionary<string, string> { ["CF-Visitor"] = "{\"scheme\":\"https\"}" });
    Assert.Eq(cfLogin.Status, HttpStatusCode.OK, "login behind Cloudflare visitor header");
    string cfCookie = string.Join("; ", cfLogin.Response.Headers.TryGetValues("Set-Cookie", out var sc3) ? sc3 : []);
    Assert.True(cfCookie.Contains("; secure", StringComparison.OrdinalIgnoreCase), "Secure cookie from CF-Visitor fallback");

    // JSON endpoints require application/json (blocks simple cross-site form posts / login CSRF).
    using var textClient = new TestClient(server.BaseUrl);
    var textLogin = await textClient.SendAsync(HttpMethod.Post, "/api/auth/login",
        content: new StringContent(JsonSerializer.Serialize(new { username = "admin", password = currentPassword }), Encoding.UTF8, "text/plain"));
    Assert.Eq(textLogin.Status, HttpStatusCode.BadRequest, "JSON body with text/plain content type is rejected");

    // Untrusted direct peer: forwarding headers from non-proxy peers must be ignored completely.
    await using var untrusted = await TestServer.StartAsync(root: ParallelRoot(work, "untrusted"), adminPassword: currentPassword,
        instanceName: "Untrusted Cloud", extraEnv: new Dictionary<string, string> { ["CLIPSTUDIO__TRUSTED_PROXIES"] = "10.0.0.0/8" });
    using var spoof = new TestClient(untrusted.BaseUrl);
    var spoofLogin = await spoof.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = currentPassword },
        headers: new Dictionary<string, string> { ["X-Forwarded-Proto"] = "https", ["CF-Connecting-IP"] = "203.0.113.9", ["CF-Visitor"] = "{\"scheme\":\"https\"}" });
    Assert.Eq(spoofLogin.Status, HttpStatusCode.OK, "login at untrusted peer");
    string spoofCookie = string.Join("; ", spoofLogin.Response.Headers.TryGetValues("Set-Cookie", out var sc4) ? sc4 : []);
    Assert.True(!spoofCookie.Contains("; secure", StringComparison.OrdinalIgnoreCase), "untrusted X-Forwarded-Proto must not make the cookie Secure");
    Assert.True(!(spoofLogin.Response.Headers.TryGetValues("Strict-Transport-Security", out _)), "untrusted X-Forwarded-Proto must not trigger HSTS");

    // Rotating CF-Connecting-IP from an untrusted peer must not reset the login limiter (real peer 127.0.0.1 is used).
    HttpStatusCode last = HttpStatusCode.OK;
    for (int i = 0; i < 11; i++)
    {
        using var attacker = new TestClient(untrusted.BaseUrl);
        var r = await attacker.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "admin", password = "wrong-password" },
            headers: new Dictionary<string, string> { ["CF-Connecting-IP"] = $"203.0.113.{i + 1}" });
        last = r.Status;
    }
    Assert.Eq(last, HttpStatusCode.TooManyRequests, "spoofed CF-Connecting-IP rotates do not bypass the login limiter");

    // Large upload still works after the global body limit was reduced to 1 MB for JSON endpoints.
    string largeId = RandomId();
    string largeFile = await MakeClipAsync("large-upload-" + largeId[..6], largeId, idTag: false, width: 1280, height: 720, seconds: 10);
    long largeSize = new FileInfo(largeFile).Length;
    Assert.True(largeSize > 1024 * 1024, "fixture for large upload exceeds 1 MB (" + largeSize + ")");
    var largeUp = await UploadAsync(deviceClient!, largeFile, xClipId: largeId, clientSha: await TestJson.Sha256Async(largeFile));
    Assert.Eq(largeUp.Status, HttpStatusCode.Created, "upload larger than the JSON body limit: " + largeUp.Raw[..Math.Min(200, largeUp.Raw.Length)]);
    Assert.Eq(Assert.Str(largeUp.Body, "id"), largeId, "large upload clip id");
    Assert.Eq((await deviceClient!.SendAsync(HttpMethod.Delete, "/api/v1/clips/" + largeId)).Status, HttpStatusCode.NoContent, "cleanup large upload");
});

int passed = results.Count(r => r.Ok);
int failed = results.Count(r => !r.Ok);
Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed");
if (failed > 0)
{
    foreach (var r in results.Where(r => !r.Ok)) Console.WriteLine($"  - {r.Name}: {r.Error}");
}

if (admin != null) admin.Dispose();
if (deviceClient != null) deviceClient.Dispose();
if (server != null) await server.DisposeAsync();
try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); } catch { /* temp files may still be locked */ }
Console.WriteLine(failed == 0 ? "ALL TESTS PASSED" : "TESTS FAILED");
return failed == 0 ? 0 : 1;

static string ParallelRoot(string work, string name) => Path.Combine(work, name);
