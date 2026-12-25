using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Data;

namespace ClipStudio.Cloud.Endpoints;

public static class DeviceEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/devices", List);
        app.MapPost("/api/v1/devices", CreateAsync);
        app.MapPatch("/api/v1/devices/{id}", RenameAsync);
        app.MapDelete("/api/v1/devices/{id}", Revoke);
    }

    private static IResult List(HttpContext ctx, CloudServices s)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: false);
        if (error != null) return error;
        return Results.Json(s.Devices.List().Select(Dtos.Device).ToList());
    }

    private static async Task<IResult> CreateAsync(HttpContext ctx, CloudServices s)
    {
        var (session, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        var req = await JsonBody.ReadAsync<DeviceRequest>(ctx).ConfigureAwait(false);
        string name = (req?.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > 80) return Errors.BadRequest("invalid_name", "Device name must be 1-80 characters.");

        string token = "csd_" + TokenService.RandomToken(32); // 43 chars after the prefix
        var device = new DeviceRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Platform = "windows",
            TokenHash = TokenService.Sha256Hex(token),
            TokenPrefix = token[..10],
            CreatedAt = CloudTime.NowIso(),
            CreatedBy = session!.Username
        };
        s.Devices.Insert(device);
        var saved = s.Devices.List().FirstOrDefault(d => d.Id == device.Id) ?? device;
        return Results.Json(new { device = Dtos.Device(saved), token }, statusCode: 201);
    }

    private static async Task<IResult> RenameAsync(HttpContext ctx, CloudServices s, string id)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        var req = await JsonBody.ReadAsync<DeviceRequest>(ctx).ConfigureAwait(false);
        string name = (req?.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > 80) return Errors.BadRequest("invalid_name", "Device name must be 1-80 characters.");
        if (s.Devices.Get(id) == null) return Errors.NotFound("Device not found.");
        s.Devices.Rename(id, name);
        var saved = s.Devices.List().FirstOrDefault(d => d.Id == id)!;
        return Results.Json(Dtos.Device(saved));
    }

    private static IResult Revoke(HttpContext ctx, CloudServices s, string id)
    {
        var (_, error) = RequestAuth.RequireCookie(s, ctx, csrf: true);
        if (error != null) return error;
        if (s.Devices.Get(id) == null) return Errors.NotFound("Device not found.");
        s.Devices.Revoke(id, CloudTime.NowIso());
        return Results.NoContent();
    }

    public sealed class DeviceRequest
    {
        public string? Name { get; set; }
    }
}
