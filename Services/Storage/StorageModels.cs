namespace Onda.Services;

public sealed record PersistedGuestIdentity(
    string GuestId,
    string Name,
    int AvatarTone);

public sealed record PersistedRoom(
    string Id,
    string Name,
    string OwnerId,
    string OwnerName,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset? EmptySince,
    string? PasswordSalt,
    string? PasswordHash,
    int MaxParticipants,
    bool IsLocked = false);

public sealed record StoredAttachment(
    string Id,
    string RoomId,
    string MessageId,
    string FileName,
    string ContentType,
    long SizeBytes,
    DateTimeOffset CreatedAt);
