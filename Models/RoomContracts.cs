namespace Onda.Models;

public sealed record ParticipantView(
    string Id,
    string Name,
    int ColorIndex,
    bool IsOwner,
    bool MicOn,
    bool CameraOn,
    bool ScreenOn,
    bool ScreenWithAudio,
    bool Speaking,
    DateTimeOffset JoinedAt,
    bool IsPunished = false,
    DateTimeOffset? PunishedUntil = null,
    bool MicBlocked = false,
    bool CameraBlocked = false,
    bool ScreenBlocked = false,
    bool ChatBlocked = false,
    bool ScreenAudioBlocked = false,
    bool HandRaised = false,
    string ConnectionQuality = ConnectionQualityLevels.Unknown);

public static class ConnectionQualityLevels
{
    public const string Excellent = "excellent";
    public const string Good = "good";
    public const string Poor = "poor";
    public const string Unknown = "unknown";

    public static string Normalize(string? value) => value switch
    {
        Excellent => Excellent,
        Good => Good,
        Poor => Poor,
        _ => Unknown
    };
}

public sealed record ChatAttachmentView(
    string Id,
    string FileName,
    long SizeBytes,
    string ContentType,
    bool IsImage)
{
    public string SizeLabel => SizeBytes switch
    {
        >= 1024L * 1024 * 1024 => $"{SizeBytes / (1024d * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{SizeBytes / (1024d * 1024):0.#} MB",
        >= 1024 => $"{SizeBytes / 1024d:0.#} KB",
        _ => $"{SizeBytes} B"
    };
}

public sealed record ChatMessageView(
    string Id,
    string? SenderId,
    string SenderName,
    string Text,
    DateTimeOffset SentAt,
    bool IsSystem,
    ChatAttachmentView? Attachment = null);

public sealed record RoomView(
    string Id,
    string Name,
    bool HasPassword,
    int MaxParticipants,
    DateTimeOffset CreatedAt,
    string OwnerName,
    IReadOnlyList<ParticipantView> Participants,
    IReadOnlyList<ChatMessageView> Messages,
    bool IsLocked = false,
    DateTimeOffset? MuteAllRequestedAt = null);

public sealed record RoomReactionView(
    string RoomId,
    string GuestId,
    string GuestName,
    string Emoji,
    DateTimeOffset SentAt);

public sealed record RoomPersonView(string Name, int ColorIndex, bool Speaking);

public sealed record RoomSummaryView(
    string Id,
    string Name,
    bool HasPassword,
    int ParticipantCount,
    int MaxParticipants,
    DateTimeOffset CreatedAt,
    string OwnerName,
    IReadOnlyList<RoomPersonView> People);

public sealed record RoomInfoView(
    string Id,
    string Name,
    bool HasPassword,
    bool RequiresPassword,
    bool IsFull,
    bool IsOwner,
    int ParticipantCount,
    int MaxParticipants,
    string OwnerName,
    bool IsLocked = false);

public sealed record RelaySignal(string RoomId, string FromId, string ToId, string Payload);

public sealed record RoomBanView(
    string Id,
    string GuestName,
    string Reason,
    DateTimeOffset BannedAt,
    DateTimeOffset? ExpiresAt,
    string BannedByName,
    string DeviceId,
    bool Permanent);

public sealed record ModerationNoticeView(
    string Kind,
    string? Reason,
    DateTimeOffset? Until,
    bool Permanent);

public enum JoinRoomStatus
{
    Success,
    NotFound,
    WrongPassword,
    Full,
    InvalidInput,
    Banned,
    Locked
}

public sealed record JoinRoomResult(
    JoinRoomStatus Status,
    string? Error,
    RoomView? Room,
    RoomBanView? Ban = null,
    // Only returned to the guest that joined; never part of RoomView.
    string? PresenceToken = null);

public sealed record CreateRoomResult(bool Success, string? RoomCode, string? Error);

public sealed record CreateHandoffResult(bool Success, string? Token, string? Error);

public sealed record RedeemHandoffResult(bool Success, string? Name, int AvatarTone, string? Error);
