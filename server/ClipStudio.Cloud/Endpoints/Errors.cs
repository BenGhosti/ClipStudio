namespace ClipStudio.Cloud.Endpoints;

/// <summary>Uniform JSON error responses: { "error": "code", "message": "text" }.</summary>
public static class Errors
{
    public static IResult Json(int status, string code, string message) =>
        Results.Json(new { error = code, message }, statusCode: status);

    public static IResult BadRequest(string code, string message) => Json(400, code, message);
    public static IResult Unauthorized(string message = "Authentication required.") => Json(401, "unauthorized", message);
    public static IResult Forbidden(string code, string message) => Json(403, code, message);
    public static IResult NotFound(string message = "Not found.") => Json(404, "not_found", message);
    public static IResult Gone(string message = "Clip was deleted.") => Json(410, "gone", message);
    public static IResult TooMany(string message = "Too many attempts. Try again later.") => Json(429, "rate_limited", message);
    public static IResult Csrf() => Json(403, "csrf", "Missing or invalid CSRF token.");
    public static IResult Internal(string message = "Internal server error.") => Json(500, "internal_error", message);
}
