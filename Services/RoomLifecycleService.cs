using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

internal sealed record JoinLifecycleOutcome(
    JoinRoomResult Result,
    bool Changed,
    bool ChatChanged);

internal sealed record LifecycleOutcome(
    bool Success,
    string? Error,
    bool Changed,
    bool ChatChanged);

/// <summary>
/// Núcleo de salas: carregamento, criação, entrada, saída, renomeação,
/// snapshots e persistência. Este serviço é o dono do lock que protege o
/// dicionário de salas e o RoomState compartilhado: o chamador deve segurar
/// <see cref="SyncRoot"/> ao usar os membros internos. O RoomService usa esse
/// mesmo lock e continua responsável pelos eventos públicos.
/// </summary>
public sealed class RoomLifecycleService
{
    private const int MaxRooms = 500;
    private static readonly TimeSpan EmptyRoomGrace = TimeSpan.FromMinutes(30);
    private const string RoomCodeAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    internal object SyncRoot { get; } = new();
    private readonly Dictionary<string, RoomState> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly ChatStore _chatStore;
    private readonly RoomPasswordService _passwords;
    private readonly RoomPresenceService _presence;
    private readonly RoomChatService _chat;
    private readonly RoomModerationService _moderation;
    private readonly MediaOptions _media;
    private readonly TimeProvider _time;
    private readonly ILogger<RoomLifecycleService> _logger;

    public RoomLifecycleService(
        ChatStore chatStore,
        RoomPasswordService passwords,
        RoomPresenceService presence,
        RoomChatService chat,
        RoomModerationService moderation,
        MediaOptions media,
        TimeProvider time,
        ILogger<RoomLifecycleService> logger)
    {
        _chatStore = chatStore;
        _passwords = passwords;
        _presence = presence;
        _chat = chat;
        _moderation = moderation;
        _media = media;
        _time = time;
        _logger = logger;
    }

    internal bool TryGet(string code, out RoomState room) => _rooms.TryGetValue(code, out room!);

    internal bool Contains(string code) => _rooms.ContainsKey(code);

    internal int Count => _rooms.Count;

    internal IReadOnlyCollection<RoomState> Values => _rooms.Values;

    internal bool Remove(string roomId) => _rooms.Remove(roomId);

    internal RoomState? Ensure(string code)
    {
        if (_rooms.TryGetValue(code, out var loaded))
        {
            return loaded;
        }

        PersistedRoom? persisted;
        try
        {
            persisted = _chatStore.GetRoom(code);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load room {RoomCode} from SQLite.", code);
            return null;
        }

        if (persisted is null)
        {
            return null;
        }

        var max = _media.EffectiveMaxParticipants;
        var room = new RoomState
        {
            Id = persisted.Id,
            Name = persisted.Name,
            OwnerId = persisted.OwnerId,
            OwnerName = persisted.OwnerName,
            CreatedAt = persisted.CreatedAt,
            LastActivityAt = persisted.LastActivityAt,
            EmptySince = persisted.EmptySince,
            PasswordSalt = persisted.PasswordSalt,
            PasswordHash = persisted.PasswordHash,
            IsLocked = persisted.IsLocked,
            MaxParticipants = persisted.MaxParticipants > 0
                ? Math.Clamp(persisted.MaxParticipants, 2, max)
                : max
        };

        _rooms[room.Id] = room;
        _logger.LogInformation("Room {RoomCode} loaded from SQLite.", room.Id);
        return room;
    }

    internal CreateRoomResult CreateRoom(
        string? rawName,
        string? password,
        string ownerId,
        string? ownerName,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
        {
            return new CreateRoomResult(false, null, "Sessão inválida. Recarregue a página.");
        }

        if (!InputRules.TryNormalizeDisplayName(ownerName, out var normalizedOwnerName, out var ownerError))
        {
            return new CreateRoomResult(false, null, ownerError);
        }

        if (!InputRules.TryNormalizeRoomName(rawName, out var roomName, out var nameError))
        {
            return new CreateRoomResult(false, null, nameError);
        }

        string? passwordSalt = null;
        string? passwordHash = null;
        if (!string.IsNullOrWhiteSpace(password))
        {
            if (!InputRules.TryNormalizePassword(password, out var normalizedPassword, out var passwordError))
            {
                return new CreateRoomResult(false, null, passwordError);
            }

            passwordSalt = _passwords.CreateSalt();
            passwordHash = _passwords.HashPassword(normalizedPassword, passwordSalt);
        }

        if (_rooms.Count >= MaxRooms || _chatStore.CountRooms() >= MaxRooms)
        {
            var expired = _chatStore.DeleteExpiredEmptyRooms(now - EmptyRoomGrace);
            foreach (var expiredId in expired)
            {
                _rooms.Remove(expiredId);
                _chatStore.DeleteRoomAttachmentFiles(expiredId);
            }

            if (_chatStore.CountRooms() >= MaxRooms)
            {
                return new CreateRoomResult(false, null, "Muitas salas ativas. Tente novamente em instantes.");
            }
        }

        var code = GenerateUniqueRoomCode();
        var room = new RoomState
        {
            Id = code,
            Name = roomName,
            OwnerId = ownerId,
            OwnerName = normalizedOwnerName,
            CreatedAt = now,
            LastActivityAt = now,
            EmptySince = now,
            PasswordSalt = passwordSalt,
            PasswordHash = passwordHash,
            MaxParticipants = _media.EffectiveMaxParticipants
        };

        try
        {
            _chatStore.InsertRoom(
                room.Id,
                room.Name,
                room.OwnerId,
                room.OwnerName,
                room.CreatedAt,
                room.PasswordSalt,
                room.PasswordHash,
                room.EmptySince,
                room.MaxParticipants,
                room.IsLocked);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist room {RoomCode}.", room.Id);
            return new CreateRoomResult(false, null, "Não foi possível criar a sala agora. Tente novamente.");
        }

        _rooms.Add(code, room);
        _logger.LogInformation("Room {RoomCode} created by {OwnerName}.", room.Id, normalizedOwnerName);
        return new CreateRoomResult(true, room.Id, null);
    }

    internal RoomInfoView GetRoomInfo(RoomState room, string guestId)
    {
        var isParticipant = room.Participants.ContainsKey(guestId);
        var isOwner = string.Equals(room.OwnerId, guestId, StringComparison.Ordinal);
        return new RoomInfoView(
            room.Id,
            room.Name,
            room.HasPassword,
            RequiresPassword: room.HasPassword && !isOwner && !isParticipant,
            IsFull: !isParticipant && room.Participants.Count >= room.MaxParticipants,
            IsOwner: isOwner,
            ParticipantCount: room.Participants.Count,
            MaxParticipants: room.MaxParticipants,
            OwnerName: room.OwnerName,
            IsLocked: room.IsLocked);
    }

    internal IReadOnlyList<RoomSummaryView> GetActiveRooms() =>
        _rooms.Values
            .Where(r => r.Participants.Count > 0)
            .OrderByDescending(r => r.Participants.Count)
            .ThenByDescending(r => r.LastActivityAt)
            .Select(ToSummary)
            .ToArray();

    internal JoinLifecycleOutcome Join(
        RoomState room,
        string code,
        string guestId,
        string normalizedName,
        int avatarTone,
        string? password,
        string? deviceId,
        PasswordSnapshot? passwordSnapshot,
        DateTimeOffset now)
    {
        RoomView? snapshot = null;
        var status = JoinRoomStatus.Success;
        string? error = null;
        string? presenceToken = null;
        var changed = false;
        var chatChanged = false;

        var normalizedDeviceId = RoomModerationService.NormalizeDeviceId(deviceId);
        if (!string.IsNullOrEmpty(normalizedDeviceId))
        {
            var ban = _moderation.GetActiveBan(room.Id, normalizedDeviceId, now);
            if (ban is not null)
            {
                return new JoinLifecycleOutcome(
                    new JoinRoomResult(
                        JoinRoomStatus.Banned,
                        string.IsNullOrWhiteSpace(ban.Reason)
                            ? "Você foi banido desta sala."
                            : $"Você foi banido desta sala: {ban.Reason}",
                        null,
                        ban),
                    false,
                    false);
            }
        }

        if (room.RevokedGuestIds.Contains(guestId))
        {
            return new JoinLifecycleOutcome(
                new JoinRoomResult(
                    JoinRoomStatus.InvalidInput,
                    "Esta sessão foi transferida para outro dispositivo. Entre novamente.",
                    null),
                false,
                false);
        }

        if (room.IsLocked &&
            !room.Participants.ContainsKey(guestId) &&
            !string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
        {
            return new JoinLifecycleOutcome(
                new JoinRoomResult(
                    JoinRoomStatus.Locked,
                    "A sala está bloqueada para novas entradas.",
                    null),
                false,
                false);
        }

        var handoffBypass = room.HandoffBypassGuestIds.Remove(guestId);
        if (room.Participants.TryGetValue(guestId, out var existing))
        {
            // Rejoining the same room within the same circuit: refresh presence.
            var nameChanged = !string.Equals(existing.Name, normalizedName, StringComparison.Ordinal);
            existing.Name = normalizedName;
            existing.LastSeen = now;
            if (!string.IsNullOrEmpty(normalizedDeviceId))
            {
                existing.DeviceId = normalizedDeviceId;
            }
            if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
            {
                room.OwnerName = normalizedName;
                if (nameChanged)
                {
                    PersistOwnerName(room, normalizedName, now);
                }
            }

            room.LastActivityAt = now;
            var wasEmpty = room.EmptySince is not null;
            if (wasEmpty)
            {
                room.EmptySince = null;
                PersistEmptySince(room);
            }
            changed = nameChanged || wasEmpty;
            _moderation.ClearNotice(room.Id, guestId);
            presenceToken = existing.PresenceToken;
            snapshot = ToView(room, includeMessages: true);
        }
        else if (room.HasPassword && !string.Equals(room.OwnerId, guestId, StringComparison.Ordinal) && !handoffBypass)
        {
            if (_passwords.HasAccess(room.Id, room.PasswordHash, guestId))
            {
                // O convidado já provou a senha atual desta sala. Vale para
                // reentradas após restart do site ou fechamento da aba.
                _passwords.ResetFailures(code);
            }
            else if (_passwords.TryGetLockout(code, now, out var retryAfter))
            {
                status = JoinRoomStatus.WrongPassword;
                error = $"Muitas tentativas. Tente novamente em {Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))} segundos.";
            }
            else if (!string.IsNullOrWhiteSpace(password) &&
                     _passwords.Check(password, room.PasswordSalt, room.PasswordHash, passwordSnapshot))
            {
                _passwords.ResetFailures(code);
                _passwords.GrantAccess(room.Id, room.PasswordHash, guestId, now);
            }
            else
            {
                // Só conta tentativa quando uma senha foi realmente enviada.
                // A checagem automática de reentrada não pode travar a sala.
                if (!string.IsNullOrWhiteSpace(password))
                {
                    _passwords.RegisterFailure(code, now);
                }

                status = JoinRoomStatus.WrongPassword;
                error = "Senha incorreta. Tente novamente.";
            }
        }

        if (status == JoinRoomStatus.Success && snapshot is null)
        {
            if (room.Participants.Count >= room.MaxParticipants)
            {
                status = JoinRoomStatus.Full;
                error = "Esta sala já está cheia.";
            }
            else
            {
                var isOwner = string.Equals(room.OwnerId, guestId, StringComparison.Ordinal);
                if (!isOwner &&
                    room.Participants.Count == 0 &&
                    string.Equals(room.OwnerName, normalizedName, StringComparison.OrdinalIgnoreCase))
                {
                    // Process restarts before this identity was persisted left
                    // the room owner id orphaned. If the room is empty and the
                    // returning guest uses the recorded owner name, restore it
                    // instead of leaving the room without an administrator.
                    isOwner = true;
                    room.OwnerId = guestId;
                    room.OwnerName = normalizedName;
                    PersistOwner(room, now);
                    chatChanged |= _chat.AddSystemMessage(
                        room,
                        $"A administração da sala foi restaurada para {normalizedName}.");
                }
                if (isOwner)
                {
                    room.OwnerName = normalizedName;
                    PersistOwnerName(room, normalizedName, now);
                }

                room.Participants[guestId] = new ParticipantState
                {
                    Id = guestId,
                    Name = normalizedName,
                    AvatarTone = Math.Clamp(avatarTone, 0, GuestSession.AvatarToneCount - 1),
                    JoinedAt = now,
                    LastSeen = now,
                    LastClientSeen = now,
                    DeviceId = normalizedDeviceId,
                    PresenceToken = _presence.NewToken()
                };
                presenceToken = room.Participants[guestId].PresenceToken;

                room.EmptySince = null;
                PersistEmptySince(room);
                StartVisit(room, room.Participants[guestId]);
                chatChanged |= _chat.AddSystemMessage(room, $"{normalizedName} entrou na sala.");
                _moderation.ClearNotice(room.Id, guestId);
                room.LastActivityAt = now;
                snapshot = ToView(room, includeMessages: true);
                changed = true;
            }
        }

        return new JoinLifecycleOutcome(
            new JoinRoomResult(status, status == JoinRoomStatus.Success ? null : error, snapshot, null, presenceToken),
            changed,
            chatChanged);
    }

    internal LifecycleOutcome Leave(RoomState room, string guestId, DateTimeOffset now)
    {
        var changed = false;
        var chatChanged = false;
        if (room.Participants.Remove(guestId, out var participant))
        {
            EndVisit(room, guestId, now);
            room.LastActivityAt = now;
            if (room.Participants.Count == 0)
            {
                room.EmptySince = now;
                changed = true;
            }
            else if (room.EmptySince is not null)
            {
                room.EmptySince = null;
                changed = true;
            }

            PersistEmptySince(room);
            chatChanged = _chat.AddSystemMessage(room, $"{participant.Name} saiu da sala.");
            changed = true;
        }

        return new LifecycleOutcome(true, null, changed, chatChanged);
    }

    internal LifecycleOutcome Rename(
        RoomState room,
        string guestId,
        string normalizedName,
        DateTimeOffset now)
    {
        if (!room.Participants.TryGetValue(guestId, out var participant))
        {
            return new LifecycleOutcome(false, "Você não está mais nesta sala.", false, false);
        }

        if (string.Equals(participant.Name, normalizedName, StringComparison.Ordinal))
        {
            return new LifecycleOutcome(true, null, false, false);
        }

        participant.Name = normalizedName;
        participant.LastSeen = now;
        if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
        {
            room.OwnerName = normalizedName;
            PersistOwnerName(room, normalizedName, now);
        }

        room.LastActivityAt = now;
        return new LifecycleOutcome(true, null, true, false);
    }

    internal RoomView ToView(RoomState room, bool includeMessages = false)
    {
        var now = _time.GetUtcNow();
        var participants = room.Participants.Values
            .OrderBy(p => p.JoinedAt)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => new ParticipantView(
                p.Id,
                p.Name,
                p.AvatarTone,
                string.Equals(p.Id, room.OwnerId, StringComparison.Ordinal),
                p.MicOn,
                p.CameraOn,
                p.ScreenOn,
                p.ScreenWithAudio,
                p.Speaking,
                p.JoinedAt,
                p.PunishedUntil is { } until && until > now,
                p.PunishedUntil is { } punishedUntil && punishedUntil > now
                    ? punishedUntil
                    : null,
                p.MicBlocked,
                p.CameraBlocked,
                p.ScreenBlocked,
                p.ChatBlocked,
                p.ScreenAudioBlocked,
                p.HandRaised,
                p.ConnectionQuality))
            .ToArray();

        IReadOnlyList<ChatMessageView> messages = includeMessages
            ? _chat.GetMessages(room.Id)
            : [];

        return new RoomView(
            room.Id,
            room.Name,
            room.HasPassword,
            room.MaxParticipants,
            room.CreatedAt,
            room.OwnerName,
            participants,
            messages,
            room.IsLocked,
            room.MuteAllRequestedAt);
    }

    internal RoomSummaryView ToSummary(RoomState room)
    {
        var people = room.Participants.Values
            .OrderBy(p => p.JoinedAt)
            .Take(4)
            .Select(p => new RoomPersonView(p.Name, p.AvatarTone, false))
            .ToArray();

        return new RoomSummaryView(
            room.Id,
            room.Name,
            room.HasPassword,
            room.Participants.Count,
            room.MaxParticipants,
            room.CreatedAt,
            room.OwnerName,
            people);
    }

    internal void PersistEmptySince(RoomState room)
    {
        try
        {
            _chatStore.SetEmptySince(room.Id, room.EmptySince);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist the empty state for room {RoomCode}.", room.Id);
        }
    }

    internal void PersistLocked(RoomState room, DateTimeOffset now)
    {
        try
        {
            _chatStore.SetRoomLocked(room.Id, room.IsLocked, now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist the lock state for room {RoomCode}.", room.Id);
        }
    }

    internal void StartVisit(RoomState room, ParticipantState participant)
    {
        try
        {
            _chatStore.StartVisit(
                room.Id,
                participant.Id,
                participant.Name,
                participant.AvatarTone,
                participant.JoinedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist the visit to room {RoomCode}.", room.Id);
        }
    }

    internal void EndVisit(RoomState room, string guestId, DateTimeOffset leftAt)
    {
        try
        {
            _chatStore.EndVisit(room.Id, guestId, leftAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist the exit from room {RoomCode}.", room.Id);
        }
    }

    internal void PersistOwnerName(RoomState room, string ownerName, DateTimeOffset now)
    {
        try
        {
            _chatStore.UpdateOwnerName(room.Id, ownerName, now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist owner name for room {RoomCode}.", room.Id);
        }
    }

    internal void PersistOwner(RoomState room, DateTimeOffset now)
    {
        try
        {
            _chatStore.UpdateOwner(room.Id, room.OwnerId, room.OwnerName, now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist owner for room {RoomCode}.", room.Id);
        }
    }

    private string GenerateUniqueRoomCode()
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var chars = new char[6];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = RoomCodeAlphabet[RandomNumberGenerator.GetInt32(RoomCodeAlphabet.Length)];
            }

            var candidate = new string(chars);
            if (!_rooms.ContainsKey(candidate) && !_chatStore.RoomExists(candidate))
            {
                return candidate;
            }
        }

        // Extremely unlikely fallback.
        return Guid.NewGuid().ToString("N")[..10];
    }
}
