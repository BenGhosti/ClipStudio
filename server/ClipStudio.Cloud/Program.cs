using System.Text.Json;
using ClipStudio.Cloud;
using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Endpoints;
using ClipStudio.Cloud.Jobs;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});

// JSON API bodies are tiny; only the upload endpoint raises the body limit (to CLIPSTUDIO__MAX_UPLOAD_MB) after
// authenticating the device token. This keeps anonymous endpoints from accepting unbounded request bodies.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 1024 * 1024);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});
builder.Logging.SetMinimumLevel(LogLevel.Information);
// Do not log request URLs: share links contain their secret token in the path.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

var options = new CloudOptions();
builder.Configuration.GetSection("ClipStudio").Bind(options);
options.ApplyEnvironment();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<CloudServices>();
builder.Services.AddHostedService<CloudWorker>();

var app = builder.Build();
var services = app.Services.GetRequiredService<CloudServices>();
await services.Media.InitializeAsync();

app.Logger.LogInformation("ClipStudio Cloud {Version} - instance '{Instance}', clips: {Clips}, appdata: {App}, base URL: {BaseUrl}",
    services.Version, services.Options.InstanceName, services.Store.ClipsRoot, services.Store.AppRoot, services.BaseUrl);
app.Logger.LogInformation("HTTPS/proxy policy: trusted proxies={Proxies}, force secure cookies={ForceSecure}",
    string.IsNullOrWhiteSpace(options.TrustedProxies) ? "loopback/private peers" : options.TrustedProxies, options.ForceSecureCookies);

// Security headers (share pages get a stricter referrer policy; CSP allows inline style attributes used by the watermark).
app.Use(async (ctx, next) =>
{
    var headers = ctx.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = ctx.Request.Path.StartsWithSegments("/s") ? "no-referrer" : "same-origin";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
    headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; media-src 'self' blob:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    // HSTS only on requests that actually arrived over HTTPS (TLS terminated at the reverse proxy, X-Forwarded-Proto).
    if (RequestAuth.IsHttps(ctx, options)) headers["Strict-Transport-Security"] = "max-age=31536000";
    // API JSON responses (session/me, login, clip lists, ...) must never be cached by browsers or shared proxies.
    ctx.Response.OnStarting(() =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api") &&
            ctx.Response.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true &&
            Microsoft.Extensions.Primitives.StringValues.IsNullOrEmpty(ctx.Response.Headers.CacheControl))
            ctx.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    });
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Unhashed UI assets: always revalidate so browsers pick up a new version after an update.
    OnPrepareResponse = c =>
    {
        if (!c.Context.Request.Path.StartsWithSegments("/branding")) c.Context.Response.Headers.CacheControl = "no-cache";
    }
});

app.MapGet("/branding/logo.svg", (HttpContext ctx, CloudServices s) =>
{
    string path = Path.Combine(s.Store.BrandingDir, "logo.svg");
    if (!File.Exists(path)) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "public, max-age=300";
    return Results.File(path, "image/svg+xml");
});

AuthEndpoints.Map(app);
ClipEndpoints.Map(app);
ShareEndpoints.Map(app);
DeviceEndpoints.Map(app);
AdminEndpoints.Map(app);

// SPA fallback for the admin web UI (history routes like /login, /devices, /clip/{id}); API and share paths stay 404.
app.MapFallback(async ctx =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)) { ctx.Response.StatusCode = 404; return; }
    string path = ctx.Request.Path.Value ?? "/";
    if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/s/", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = 404;
        return;
    }
    string index = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
    if (!File.Exists(index)) { ctx.Response.StatusCode = 404; return; }
    ctx.Response.ContentType = "text/html; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-cache";
    await ctx.Response.SendFileAsync(index);
});

app.Run();
