using ClipStudio.Cloud.Data;
using ClipStudio.Core;

namespace ClipStudio.Cloud;

/// <summary>JSON DTO projections shared by the API endpoints.</summary>
public static class Dtos
{
    public static object Clip(ClipRecord c)
    {
        string displayTitle = ClipTitles.DisplayTitle(c.Title, c.Monitors);
        return new
        {
            id = c.Id,
            title = c.Title,
            displayTitle,
            recordedAtUtc = c.RecordedUtc,
            recordedOffsetMin = c.RecordedOffsetMin ?? 0,
            duration = c.Duration,
            mode = c.Mode ?? string.Empty,
            source = c.Source ?? string.Empty,
            monitors = c.Monitors ?? string.Empty,
            videoTracks = c.VideoTracks,
            audioTracks = c.AudioTracks,
            videoTitles = LibraryClip.SplitTitles(c.VideoTitles),
            audioTitles = LibraryClip.SplitTitles(c.AudioTitles),
            videoCodec = c.VideoCodec ?? string.Empty,
            audioCodec = c.AudioCodec ?? string.Empty,
            encoder = c.Encoder ?? string.Empty,
            width = c.Width,
            height = c.Height,
            fps = c.Fps,
            bitrate = c.Bitrate,
            sizeBytes = c.SizeBytes,
            sha256 = c.Sha256,
            deviceId = c.DeviceId,
            deviceName = c.DeviceName,
            originalFileName = c.OriginalFileName,
            medalSourceId = c.MedalSourceId,
            uploadedAt = c.UploadedAt,
            updatedAt = c.UpdatedAt,
            deletedAt = c.DeletedAt,
            purgedAt = c.PurgedAt,
            hasThumb = c.HasThumb,
            proxyState = c.ProxyState,
            pendingRetag = c.PendingRetag,
            version = c.Version,
            tags = ParseTags(c.TagsJson)
        };
    }

    private static Dictionary<string, string> ParseTags(string? tagsJson)
    {
        try
        {
            return string.IsNullOrWhiteSpace(tagsJson)
                ? new Dictionary<string, string>()
                : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(tagsJson) ?? new Dictionary<string, string>();
        }
        catch (System.Text.Json.JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    public static object Device(DeviceRecord d) => new
    {
        id = d.Id,
        name = d.Name,
        platform = d.Platform,
        tokenPrefix = d.TokenPrefix,
        createdAt = d.CreatedAt,
        createdBy = d.CreatedBy,
        lastSeenAt = d.LastSeenAt,
        lastIp = d.LastIp,
        revokedAt = d.RevokedAt,
        uploads = d.Uploads,
        clipCount = d.ClipCount
    };
}
