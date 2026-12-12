using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Fachada da persistência SQLite. O trabalho fica dividido em stores coesos:
/// <see cref="SqliteDatabase"/> (arquivo, esquema e backup),
/// <see cref="RoomStore"/>, <see cref="ChatMessageStore"/>,
/// <see cref="RoomAccessStore"/>, <see cref="RoomBanStore"/> e
/// <see cref="GuestIdentityRepository"/>.
/// </summary>
public sealed class ChatStore
{
    private readonly SqliteDatabase _database;
    private readonly RoomStore _rooms;
    private readonly ChatMessageStore _messages;
    private readonly RoomAccessStore _access;
    private readonly RoomBanStore _bans;
    private readonly GuestIdentityRepository _identities;
    private readonly AttachmentStore _attachments;

    public ChatStore(
        StorageOptions options,
        IHostEnvironment environment,
        ILogger<ChatStore> logger,
        ILogger<AttachmentStore>? attachmentsLogger = null)
    {
        _database = new SqliteDatabase(options, environment, logger);
        _rooms = new RoomStore(_database);
        _messages = new ChatMessageStore(_database);
        _access = new RoomAccessStore(_database);
        _bans = new RoomBanStore(_database);
        _identities = new GuestIdentityRepository(_database);
        _attachments = new AttachmentStore(
            _database,
            options,
            environment,
            attachmentsLogger
                ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AttachmentStore>.Instance);
    }

    public string DatabasePath => _database.DatabasePath;

    public bool TryCheckHealth(out string? error) => _database.TryCheckHealth(out error);

    public string CreateBackup(string directory, int retention) =>
        _database.CreateBackup(directory, retention);

    public void InsertRoom(
        string id,
        string name,
        string ownerId,
        string ownerName,
        DateTimeOffset createdAt,
        string? passwordSalt,
        string? passwordHash,
        DateTimeOffset? emptySince,
        int maxParticipants,
        bool isLocked = false) =>
        _rooms.InsertRoom(
            id,
            name,
            ownerId,
            ownerName,
            createdAt,
            passwordSalt,
            passwordHash,
            emptySince,
            maxParticipants,
            isLocked);

    public void UpdateOwnerName(string roomId, string ownerName, DateTimeOffset now) =>
        _rooms.UpdateOwnerName(roomId, ownerName, now);

    public void UpdateOwner(string roomId, string ownerId, string ownerName, DateTimeOffset now) =>
        _rooms.UpdateOwner(roomId, ownerId, ownerName, now);

    public void UpdateRoomSettings(
        string roomId,
        string name,
        int maxParticipants,
        DateTimeOffset now) =>
        _rooms.UpdateRoomSettings(roomId, name, maxParticipants, now);

    public void SetRoomLocked(string roomId, bool locked, DateTimeOffset now) =>
        _rooms.SetLocked(roomId, locked, now);

    public PersistedRoom? GetRoom(string roomId) => _rooms.GetRoom(roomId);

    public int CountRooms() => _rooms.CountRooms();

    public bool RoomExists(string roomId) => _rooms.RoomExists(roomId);

    public void SetEmptySince(string roomId, DateTimeOffset? emptySince) =>
        _rooms.SetEmptySince(roomId, emptySince);

    public void StartVisit(
        string roomId,
        string guestId,
        string guestName,
        int avatarTone,
        DateTimeOffset joinedAt) =>
        _rooms.StartVisit(roomId, guestId, guestName, avatarTone, joinedAt);

    public void EndVisit(string roomId, string guestId, DateTimeOffset leftAt) =>
        _rooms.EndVisit(roomId, guestId, leftAt);

    public IReadOnlyList<string> DeleteExpiredEmptyRooms(DateTimeOffset cutoff) =>
        _rooms.DeleteExpiredEmptyRooms(cutoff);

    public void DeleteRoom(string roomId) => _rooms.DeleteRoom(roomId);

    public void ClearAllRooms() => _rooms.ClearAllRooms();

    public bool HasRoomAccess(string roomId, string guestId, string passwordFingerprint) =>
        _access.HasRoomAccess(roomId, guestId, passwordFingerprint);

    public void GrantRoomAccess(
        string roomId,
        string guestId,
        string passwordFingerprint,
        DateTimeOffset now) =>
        _access.GrantRoomAccess(roomId, guestId, passwordFingerprint, now);

    public void RevokeRoomAccess(string roomId, string guestId) =>
        _access.RevokeRoomAccess(roomId, guestId);

    public int DeleteRoomAccessOlderThan(DateTimeOffset cutoff) =>
        _access.DeleteRoomAccessOlderThan(cutoff);

    public string AppendMessage(
        string roomId,
        string? senderId,
        string senderName,
        string body,
        DateTimeOffset sentAt,
        bool isSystem,
        int maxMessages,
        ChatAttachmentView? attachment = null)
    {
        var result = _messages.AppendMessage(
            roomId,
            senderId,
            senderName,
            body,
            sentAt,
            isSystem,
            maxMessages,
            attachment);

        foreach (var attachmentId in result.RemovedAttachmentIds)
        {
            _attachments.Delete(roomId, attachmentId);
        }

        return result.MessageId;
    }

    public Task<PendingAttachment> WriteAttachmentAsync(
        string roomId,
        string fileName,
        string contentType,
        long declaredLength,
        Stream body,
        CancellationToken cancellationToken) =>
        _attachments.WriteAsync(
            roomId,
            fileName,
            contentType,
            declaredLength,
            body,
            cancellationToken);

    public StoredAttachment? GetAttachment(string roomId, string attachmentId) =>
        _attachments.Get(roomId, attachmentId);

    public string GetAttachmentPath(string roomId, string attachmentId) =>
        _attachments.GetFilePath(roomId, attachmentId);

    public (long Bytes, int Count) GetAttachmentUsage(string roomId) =>
        _attachments.GetRoomUsage(roomId);

    public void DiscardAttachment(PendingAttachment pending) => _attachments.Discard(pending);

    public bool DeleteAttachment(string roomId, string attachmentId) =>
        _attachments.Delete(roomId, attachmentId);

    public void DeleteRoomAttachmentFiles(string roomId) => _attachments.DeleteRoomFiles(roomId);

    public void PruneAttachmentStorage(DateTimeOffset cutoff) => _attachments.PruneOrphans(cutoff);

    public long MaxAttachmentBytes => _attachments.MaxFileBytes;

    public long MaxRoomAttachmentBytes => _attachments.MaxRoomBytes;

    public long MaxTotalAttachmentBytes => _attachments.MaxTotalBytes;

    public long GetTotalAttachmentUsage() => _attachments.GetTotalUsage();

    public int MaxRoomAttachments => _attachments.MaxFilesPerRoom;

    public IReadOnlyList<ChatMessageView> GetRecentMessages(string roomId, int maxMessages) =>
        _messages.GetRecentMessages(roomId, maxMessages);

    public RoomBanView? GetActiveBan(string roomId, string deviceId, DateTimeOffset now) =>
        _bans.GetActiveBan(roomId, deviceId, now);

    public IReadOnlyList<RoomBanView> GetBans(string roomId, DateTimeOffset now) =>
        _bans.GetBans(roomId, now);

    public void UpsertBan(
        string roomId,
        string deviceId,
        string guestName,
        string reason,
        DateTimeOffset bannedAt,
        DateTimeOffset? expiresAt,
        string bannedByName) =>
        _bans.UpsertBan(roomId, deviceId, guestName, reason, bannedAt, expiresAt, bannedByName);

    public bool RemoveBan(string roomId, string banId) => _bans.RemoveBan(roomId, banId);

    public PersistedGuestIdentity? GetGuestIdentity(string tokenHash) =>
        _identities.GetGuestIdentity(tokenHash);

    public void UpsertGuestIdentity(
        string tokenHash,
        string guestId,
        string name,
        int avatarTone,
        DateTimeOffset now) =>
        _identities.UpsertGuestIdentity(tokenHash, guestId, name, avatarTone, now);

    public int DeleteGuestIdentitiesOlderThan(DateTimeOffset cutoff) =>
        _identities.DeleteOlderThan(cutoff);
}
