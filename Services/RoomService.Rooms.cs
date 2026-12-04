using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    private RoomState? EnsureRoomLocked(string code)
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
            MaxParticipants = persisted.MaxParticipants > 0
                ? Math.Clamp(persisted.MaxParticipants, 2, MaxParticipantsPerRoom)
                : MaxParticipantsPerRoom
        };

        _rooms[room.Id] = room;
        _logger.LogInformation("Room {RoomCode} loaded from SQLite.", room.Id);
        return room;
    }


    private void PersistEmptySinceLocked(RoomState room)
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


    private void StartVisitLocked(RoomState room, ParticipantState participant)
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


    private void EndVisitLocked(RoomState room, string guestId, DateTimeOffset leftAt)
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


    public CreateRoomResult CreateRoom(string? rawName, string? password, string ownerId, string? ownerName)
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

            passwordSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(PasswordSaltBytes));
            passwordHash = HashPassword(normalizedPassword, passwordSalt);
        }

        var now = _time.GetUtcNow();
        RoomState room;
        lock (_sync)
        {
            if (_rooms.Count >= MaxRooms || _chatStore.CountRooms() >= MaxRooms)
            {
                var expired = _chatStore.DeleteExpiredEmptyRooms(now - EmptyRoomGrace);
                foreach (var expiredId in expired)
                {
                    _rooms.Remove(expiredId);
                }

                if (_chatStore.CountRooms() >= MaxRooms)
                {
                    return new CreateRoomResult(false, null, "Muitas salas ativas. Tente novamente em instantes.");
                }
            }

            var code = GenerateUniqueRoomCodeLocked();
            room = new RoomState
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
                MaxParticipants = MaxParticipantsPerRoom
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
                    room.MaxParticipants);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not persist room {RoomCode}.", room.Id);
                return new CreateRoomResult(false, null, "Não foi possível criar a sala agora. Tente novamente.");
            }

            _rooms.Add(code, room);
        }

        _logger.LogInformation("Room {RoomCode} created by {OwnerName}.", room.Id, normalizedOwnerName);
        RaiseLobbyChanged();

        return new CreateRoomResult(true, room.Id, null);
    }


    /// <summary>Returns null when the room does not exist.</summary>
    public RoomInfoView? GetRoomInfo(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return null;
            }

            var isParticipant = room.Participants.ContainsKey(guestId);
            var isOwner = string.Equals(room.OwnerId, guestId, StringComparison.Ordinal);
            return new RoomInfoView(
                room.Id,
                room.Name,
                room.HasPassword,
                RequiresPassword: room.HasPassword && !isOwner && !isParticipant,
                IsFull: !isParticipant && room.Participants.Count >= room.MaxParticipants,                IsOwner: isOwner,
                ParticipantCount: room.Participants.Count,
                MaxParticipants: room.MaxParticipants,
                OwnerName: room.OwnerName);
        }
    }


    /// <summary>Checks whether a room still exists without joining it.</summary>
    public bool RoomExists(string? rawCode)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return false;
        }

        lock (_sync)
        {
            return EnsureRoomLocked(code) is not null;
        }
    }


    public RoomView? GetSnapshot(string? rawCode)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            return room is null ? null : ToViewLocked(room);
        }
    }


    /// <summary>Only rooms with people inside are shown in the lobby.</summary>
    public IReadOnlyList<RoomSummaryView> GetActiveRooms()
    {
        lock (_sync)
        {
            return _rooms.Values
                .Where(r => r.Participants.Count > 0)
                .OrderByDescending(r => r.Participants.Count)
                .ThenByDescending(r => r.LastActivityAt)
                .Select(ToSummaryLocked)
                .ToArray();
        }
    }


    public JoinRoomResult JoinRoom(        string? rawCode,
        string guestId,
        int avatarTone,
        string? guestName,
        string? password,
        string? deviceId = null)
    {
        if (string.IsNullOrWhiteSpace(guestId))
        {
            return new JoinRoomResult(JoinRoomStatus.InvalidInput, "Sessão inválida.", null);
        }

        if (!InputRules.TryNormalizeDisplayName(guestName, out var normalizedName, out var nameError))
        {
            return new JoinRoomResult(JoinRoomStatus.InvalidInput, nameError, null);
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return new JoinRoomResult(JoinRoomStatus.NotFound, "Sala não encontrada.", null);
        }

        RoomView? snapshot = null;
        var status = JoinRoomStatus.Success;
        string? error = null;
        string? presenceToken = null;
        var changed = false;
        var chatChanged = false;
        var now = _time.GetUtcNow();

        // O PBKDF2 (120k iterações) roda fora do lock global; só a leitura dos
        // dados da senha acontece sob lock.
        var passwordSnapshot = SnapshotPassword(code, guestId, password);

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return new JoinRoomResult(JoinRoomStatus.NotFound, "Essa sala não existe mais.", null);
            }

            var normalizedDeviceId = NormalizeDeviceId(deviceId);
            if (!string.IsNullOrEmpty(normalizedDeviceId))
            {
                var ban = _chatStore.GetActiveBan(room.Id, normalizedDeviceId, now);
                if (ban is not null)
                {
                    return new JoinRoomResult(
                        JoinRoomStatus.Banned,
                        string.IsNullOrWhiteSpace(ban.Reason)
                            ? "Você foi banido desta sala."
                            : $"Você foi banido desta sala: {ban.Reason}",
                        null,
                        ban);
                }
            }

            if (room.RevokedGuestIds.Contains(guestId))
            {
                return new JoinRoomResult(
                    JoinRoomStatus.InvalidInput,
                    "Esta sessão foi transferida para outro dispositivo. Entre novamente.",
                    null);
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
                        PersistOwnerNameLocked(room, normalizedName, now);
                    }
                }

                room.LastActivityAt = now;
                var wasEmpty = room.EmptySince is not null;
                if (wasEmpty)
                {
                    room.EmptySince = null;
                    PersistEmptySinceLocked(room);
                }
                changed = nameChanged || wasEmpty;
                ClearNoticeLocked(room.Id, guestId);
                presenceToken = existing.PresenceToken;
                snapshot = ToViewLocked(room, includeMessages: true);
            }
            else if (room.HasPassword && !string.Equals(room.OwnerId, guestId, StringComparison.Ordinal) && !handoffBypass)
            {
                if (HasStoredRoomAccess(room, guestId))
                {
                    // O convidado já provou a senha atual desta sala. Vale para
                    // reentradas após restart do site ou fechamento da aba.
                    ResetPasswordFailuresLocked(code);
                }
                else if (IsPasswordLockedLocked(code, now, out var retryAfter))
                {
                    status = JoinRoomStatus.WrongPassword;
                    error = $"Muitas tentativas. Tente novamente em {Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))} segundos.";
                }
                else if (!string.IsNullOrWhiteSpace(password) && CheckPassword(room, password, passwordSnapshot))
                {
                    ResetPasswordFailuresLocked(code);
                    StoreRoomAccess(room, guestId, now);
                }
                else
                {
                    // Só conta tentativa quando uma senha foi realmente enviada.
                    // A checagem automática de reentrada não pode travar a sala.
                    if (!string.IsNullOrWhiteSpace(password))
                    {
                        RegisterPasswordFailureLocked(code, now);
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
                        PersistOwnerLocked(room, now);
                        chatChanged |= AddSystemMessageLocked(
                            room,
                            $"A administração da sala foi restaurada para {normalizedName}.");
                    }
                    if (isOwner)
                    {
                        room.OwnerName = normalizedName;
                        PersistOwnerNameLocked(room, normalizedName, now);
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
                        PresenceToken = NewPresenceToken()
                    };
                    presenceToken = room.Participants[guestId].PresenceToken;

                    room.EmptySince = null;
                    PersistEmptySinceLocked(room);
                    StartVisitLocked(room, room.Participants[guestId]);
                    chatChanged |= AddSystemMessageLocked(room, $"{normalizedName} entrou na sala.");
                    ClearNoticeLocked(room.Id, guestId);
                    room.LastActivityAt = now;
                    snapshot = ToViewLocked(room, includeMessages: true);
                    changed = true;
                }
            }
        }

        if (status != JoinRoomStatus.Success || snapshot is null)
        {
            return new JoinRoomResult(status, error, null);
        }

        if (chatChanged)
        {
            RaiseChatChanged(code);
        }

        if (changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        return new JoinRoomResult(JoinRoomStatus.Success, null, snapshot, null, presenceToken);
    }


    public void LeaveRoom(string? rawCode, string guestId, bool closeIfEmpty = false)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        var changed = false;
        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return;
            }

            if (room.Participants.Remove(guestId, out var participant))
            {
                EndVisitLocked(room, guestId, now);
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

                PersistEmptySinceLocked(room);
                chatChanged = AddSystemMessageLocked(room, $"{participant.Name} saiu da sala.");
                changed = true;
            }
        }

        if (changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
    }


    public bool RenameParticipant(string? rawCode, string guestId, string? rawName, out string? error)
    {
        error = null;
        if (!InputRules.TryNormalizeDisplayName(rawName, out var normalizedName, out error))
        {
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var changed = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !room.Participants.TryGetValue(guestId, out var participant))
            {
                error = "Você não está mais nesta sala.";
                return false;
            }

            if (string.Equals(participant.Name, normalizedName, StringComparison.Ordinal))
            {
                return true;
            }

            participant.Name = normalizedName;
            participant.LastSeen = now;
            if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
            {
                room.OwnerName = normalizedName;
                PersistOwnerNameLocked(room, normalizedName, now);
            }

            room.LastActivityAt = now;
            changed = true;
        }

        if (changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        return true;
    }


    private RoomView ToViewLocked(RoomState room, bool includeMessages = false)
    {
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
                p.PunishedUntil is { } until && until > _time.GetUtcNow(),
                p.PunishedUntil is { } punishedUntil && punishedUntil > _time.GetUtcNow()
                    ? punishedUntil
                    : null,
                p.MicBlocked,
                p.CameraBlocked,
                p.ScreenBlocked,
                p.ChatBlocked,
                p.ScreenAudioBlocked))
            .ToArray();

        IReadOnlyList<ChatMessageView> messages = includeMessages
            ? LoadMessages(room.Id)
            : [];

        return new RoomView(
            room.Id,
            room.Name,
            room.HasPassword,
            room.MaxParticipants,
            room.CreatedAt,
            room.OwnerName,
            participants,
            messages);
    }


    private void PersistOwnerLocked(RoomState room, DateTimeOffset now)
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


    private RoomSummaryView ToSummaryLocked(RoomState room)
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


    private void PersistOwnerNameLocked(RoomState room, string ownerName, DateTimeOffset now)
    {
        try
        {
            _chatStore.UpdateOwnerName(room.Id, ownerName, now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist the owner name for room {RoomCode}.", room.Id);
        }
    }


    private string GenerateUniqueRoomCodeLocked()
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
