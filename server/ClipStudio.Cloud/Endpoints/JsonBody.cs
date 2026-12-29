using System.Text.Json;

namespace ClipStudio.Cloud.Endpoints;

/// <summary>Small JSON body/query helpers for minimal API endpoints.</summary>
public static class JsonBody
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    private const long MaxJsonBytes = 128 * 1024;

    public static async Task<T?> ReadAsync<T>(HttpContext ctx) where T : class
    {
        try
        {
            if (ctx.Request.ContentLength == 0) return null;
            if (ctx.Request.ContentLength is long declared && declared > MaxJsonBytes) return null;
            if (ctx.Request.ContentType is not string contentType ||
                !contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return null;
            return await JsonSerializer.DeserializeAsync<T>(ctx.Request.Body, Options, ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static int? QueryInt(HttpContext ctx, string name)
    {
        string? raw = ctx.Request.Query[name].FirstOrDefault();
        return int.TryParse(raw, out int value) ? value : null;
    }

    public static bool QueryBool(HttpContext ctx, string name)
    {
        string? raw = ctx.Request.Query[name].FirstOrDefault();
        return raw == "1" || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class LoginRequest
{
    public string? Username { get; set; }
    public string? Password { get; set; }
}
