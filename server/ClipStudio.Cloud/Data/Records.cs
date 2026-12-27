namespace ClipStudio.Cloud.Data;

public sealed class ClipRecord
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? RecordedUtc { get; set; }
    public int? RecordedOffsetMin { get; set; }
    public double Duration { get; set; }
    public string? Mode { get; set; }
    public string? Source { get; set; }
    public string? Monitors { get; set; }
    public int VideoTracks { get; set; }
    public int AudioTracks { get; set; }
    public string? VideoTitles { get; set; }
    public string? AudioTitles { get; set; }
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
    public string TagsJson { get; set; } = "{}";
    public string UploadedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public bool PendingRetag { get; set; }
    public string? DeletedAt { get; set; }
    public string? PurgedAt { get; set; }
    public string? TrashPath { get; set; }

    // Computed/joined columns (not persisted directly).
    public string? ProxyState { get; set; }
    public bool HasThumb { get; set; }
    public double ProxyProgress { get; set; }

    public bool IsDeleted => !string.IsNullOrEmpty(DeletedAt);
    public bool IsPurged => !string.IsNullOrEmpty(PurgedAt);
}

public sealed class DeviceRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Platform { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string TokenPrefix { get; set; } = string.Empty;
    public string? CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? LastSeenAt { get; set; }
    public string? LastIp { get; set; }
    public string? RevokedAt { get; set; }
    public int Uploads { get; set; }
    public int ClipCount { get; set; }
}

public sealed class SessionUser
{
    public string SessionId { get; set; } = string.Empty;
    public long UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = "admin";
    public string CsrfToken { get; set; } = string.Empty;
    public string ExpiresAt { get; set; } = string.Empty;
}

public sealed class ShareRecord
{
    public string Id { get; set; } = string.Empty;
    public string ClipId { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string TokenPrefix { get; set; } = string.Empty;
    public string? TokenCipher { get; set; }
    public string? CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ExpiresAt { get; set; }
    public string? PinHash { get; set; }
    public string? RevokedAt { get; set; }
    public int ViewCount { get; set; }
    public string? LastViewAt { get; set; }
}

public sealed class ClipPage
{
    public string? Cursor { get; set; }
    public List<ClipRecord> Clips { get; set; } = new();
    public List<ClipRecord> Deleted { get; set; } = new();
}

public sealed class ProxyRecord
{
    public string ClipId { get; set; } = string.Empty;
    public int VideoTrack { get; set; }
    public int AudioTrack { get; set; }
    public string State { get; set; } = "queued";
    public double Progress { get; set; }
    public string? FileName { get; set; }
    public string? Codec { get; set; }
    public string? Encoder { get; set; }
    public long SizeBytes { get; set; }
    public string? CreatedAt { get; set; }
    public string? LastAccessAt { get; set; }
    public string? Error { get; set; }
}

public sealed class ThumbRecord
{
    public string ClipId { get; set; } = string.Empty;
    public string? State { get; set; }
    public string? FileName { get; set; }
    public string? Error { get; set; }
    public string? CreatedAt { get; set; }
}

public sealed class UserRecord
{
    public long Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = "admin";
}

public sealed class JobRecord
{
    public long Id { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? ClipId { get; set; }
    public string? Payload { get; set; }
    public int Attempts { get; set; }
}
