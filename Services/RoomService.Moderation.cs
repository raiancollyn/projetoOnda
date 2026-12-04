using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    public RoomBanView? GetActiveBan(string? rawCode, string? deviceId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        var normalizedDeviceId = NormalizeDeviceId(deviceId);
        if (code is null || string.IsNullOrEmpty(normalizedDeviceId))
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

            try
            {
                return _chatStore.GetActiveBan(room.Id, normalizedDeviceId, _time.GetUtcNow());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not check ban for room {RoomCode}.", code);
                return null;
            }
        }
    }


    /// <summary>
    /// Returns the persisted chat log for a live room. Used by the chat panel
    /// when a ChatChanged event arrives, keeping snapshots cheap for media and
    /// speaking updates.
    /// </summary>
    public bool SetBlock(
        string? rawCode,
        string ownerId,
        string targetId,
        string action,
        bool blocked,
        out string? error)
    {
        error = null;
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            if (!room.Participants.TryGetValue(targetId, out var target))
            {
                error = "Participante não encontrado.";
                return false;
            }

            if (string.Equals(targetId, ownerId, StringComparison.Ordinal))
            {
                error = "Você não pode moderar a si mesmo.";
                return false;
            }

            var actionKey = (action ?? string.Empty).Trim().ToLowerInvariant();
            switch (actionKey)
            {
                case "all":
                    target.MicBlocked = blocked;
                    target.CameraBlocked = blocked;
                    target.ScreenBlocked = blocked;
                    target.ChatBlocked = blocked;
                    target.ScreenAudioBlocked = blocked;
                    break;
                case "mic":
                    target.MicBlocked = blocked;
                    break;
                case "camera":
                    target.CameraBlocked = blocked;
                    break;
                case "screen":
                    target.ScreenBlocked = blocked;
                    break;
                case "screen-audio":
                    target.ScreenAudioBlocked = blocked;
                    if (blocked)
                    {
                        target.ScreenWithAudio = false;
                    }
                    break;
                case "chat":
                    target.ChatBlocked = blocked;
                    break;
                default:
                    error = "Ação de bloqueio inválida.";
                    return false;
            }

            if (blocked)
            {
                if (actionKey is "all" or "mic")
                {
                    target.MicOn = false;
                    target.Speaking = false;
                }
                if (actionKey is "all" or "camera")
                {
                    target.CameraOn = false;
                }
                if (actionKey is "all" or "screen")
                {
                    target.ScreenOn = false;
                    target.ScreenWithAudio = false;
                }
            }

            var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
            var actionLabel = actionKey switch
            {
                "all" => "todas as ações",
                "mic" => "o microfone",
                "camera" => "a câmera",
                "screen" => "a tela",
                "screen-audio" => "o som da tela",
                _ => "o chat"
            };
            var verb = blocked ? "bloqueou" : "desbloqueou";
            chatChanged = AddSystemMessageLocked(
                room,
                $"{ownerName} {verb} {actionLabel} de {target.Name}.");
            room.LastActivityAt = now;
        }

        RaiseRoomChanged(code);
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public bool SetPunishment(
        string? rawCode,
        string ownerId,
        string targetId,
        int? durationMinutes,
        bool remove,
        out string? error)
    {
        error = null;
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            if (!room.Participants.TryGetValue(targetId, out var target) ||
                string.Equals(targetId, ownerId, StringComparison.Ordinal))
            {
                error = "Participante inválido.";
                return false;
            }

            var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
            if (remove)
            {
                if (target.PunishedUntil is null)
                {
                    error = "Este participante não está de castigo.";
                    return false;
                }

                target.PunishedUntil = null;
                chatChanged = AddSystemMessageLocked(
                    room,
                    $"{ownerName} removeu o castigo de {target.Name}.");
            }
            else
            {
                if (durationMinutes is not { } minutes || minutes is < 1 or > 10080)
                {
                    error = "Informe um castigo entre 1 minuto e 7 dias.";
                    return false;
                }

                target.PunishedUntil = now.AddMinutes(minutes);
                target.MicOn = false;
                target.CameraOn = false;
                target.ScreenOn = false;
                target.ScreenWithAudio = false;
                target.Speaking = false;
                chatChanged = AddSystemMessageLocked(
                    room,
                    $"{ownerName} colocou {target.Name} de castigo por {FormatDuration(minutes)}.");
            }

            room.LastActivityAt = now;
        }

        RaiseRoomChanged(code);
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public bool KickParticipant(
        string? rawCode,
        string ownerId,
        string targetId,
        string? rawReason,
        out string? error)
    {
        error = null;
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var reason = NormalizeReason(rawReason, 300);
        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            if (!room.Participants.TryGetValue(targetId, out var target) ||
                string.Equals(targetId, ownerId, StringComparison.Ordinal))
            {
                error = "Participante inválido.";
                return false;
            }

            var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
            room.Participants.Remove(targetId);
            EndVisitLocked(room, targetId, now);
            TryRevokeRoomAccess(room.Id, targetId);
            SetNoticeLocked(
                room.Id,
                targetId,
                new ModerationNoticeView("kick", reason, null, false));

            var suffix = string.IsNullOrWhiteSpace(reason) ? string.Empty : $" Motivo: {reason}";
            chatChanged = AddSystemMessageLocked(
                room,
                $"{ownerName} expulsou {target.Name}.{suffix}");
            if (room.Participants.Count == 0)
            {
                room.EmptySince = now;
                PersistEmptySinceLocked(room);
            }
            room.LastActivityAt = now;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public bool BanParticipant(
        string? rawCode,
        string ownerId,
        string targetId,
        string? rawReason,
        int? durationMinutes,
        out RoomBanView? ban,
        out string? error)
    {
        ban = null;
        error = null;
        var reason = NormalizeReason(rawReason, 300);
        if (string.IsNullOrWhiteSpace(reason))
        {
            error = "Informe o motivo do banimento.";
            return false;
        }
        if (durationMinutes is { } minutes && minutes is < 1 or > 525600)
        {
            error = "A duração do banimento é inválida.";
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            if (!room.Participants.TryGetValue(targetId, out var target) ||
                string.Equals(targetId, ownerId, StringComparison.Ordinal))
            {
                error = "Participante inválido.";
                return false;
            }

            var deviceId = string.IsNullOrWhiteSpace(target.DeviceId)
                ? $"session:{targetId}"
                : target.DeviceId;
            DateTimeOffset? expiresAt = durationMinutes is { } duration ? now.AddMinutes(duration) : null;
            var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;

            try
            {
                _chatStore.UpsertBan(
                    room.Id,
                    deviceId,
                    target.Name,
                    reason,
                    now,
                    expiresAt,
                    ownerName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not persist a ban for room {RoomCode}.", room.Id);
                error = "Não foi possível salvar o banimento.";
                return false;
            }

            ban = new RoomBanView(
                string.Empty,
                target.Name,
                reason,
                now,
                expiresAt,
                ownerName,
                deviceId,
                expiresAt is null);

            room.Participants.Remove(targetId);
            EndVisitLocked(room, targetId, now);
            TryRevokeRoomAccess(room.Id, targetId);
            SetNoticeLocked(
                room.Id,
                targetId,
                new ModerationNoticeView("ban", reason, expiresAt, expiresAt is null));

            var durationText = expiresAt is null
                ? "permanentemente"
                : $"por {FormatDuration((int)Math.Ceiling((expiresAt.Value - now).TotalMinutes))}";
            chatChanged = AddSystemMessageLocked(
                room,
                $"{ownerName} baniu {target.Name} {durationText}. Motivo: {reason}");
            if (room.Participants.Count == 0)
            {
                room.EmptySince = now;
                PersistEmptySinceLocked(room);
            }
            room.LastActivityAt = now;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public IReadOnlyList<RoomBanView> GetBans(string? rawCode, string ownerId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return [];
        }

        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                return [];
            }
        }

        try
        {
            return _chatStore.GetBans(code, _time.GetUtcNow());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read bans for room {RoomCode}.", code);
            return [];
        }
    }


    public bool RemoveBan(string? rawCode, string ownerId, string banId, out string? error)
    {
        error = null;
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var chatChanged = false;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            try
            {
                if (!_chatStore.RemoveBan(room.Id, banId))
                {
                    error = "Banimento não encontrado.";
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not remove a ban for room {RoomCode}.", room.Id);
                error = "Não foi possível remover o banimento.";
                return false;
            }

            var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
            chatChanged = AddSystemMessageLocked(room, $"{ownerName} removeu um banimento.");
        }

        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public bool TransferOwnership(
        string? rawCode,
        string ownerId,
        string targetId,
        out string? error)
    {
        error = null;
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            if (!room.Participants.TryGetValue(targetId, out var target) ||
                string.Equals(targetId, ownerId, StringComparison.Ordinal))
            {
                error = "Escolha outro participante para administrar a sala.";
                return false;
            }

            var previousOwnerName = room.OwnerName;
            room.OwnerId = target.Id;
            room.OwnerName = target.Name;
            PersistOwnerLocked(room, now);
            chatChanged = AddSystemMessageLocked(
                room,
                $"{previousOwnerName} passou a administração da sala para {target.Name}.");
            room.LastActivityAt = now;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public bool UpdateRoomSettings(
        string? rawCode,
        string ownerId,
        string? rawName,
        int maxParticipants,
        out string? error)
    {
        error = null;
        if (!InputRules.TryNormalizeRoomName(rawName, out var name, out error))
        {
            return false;
        }
        if (maxParticipants < 2 || maxParticipants > MaxParticipantsPerRoom)
        {
            error = $"O limite deve ficar entre 2 e {MaxParticipantsPerRoom} pessoas.";
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var chatChanged = false;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            var nameChanged = !string.Equals(room.Name, name, StringComparison.Ordinal);
            var maxChanged = room.MaxParticipants != maxParticipants;
            room.Name = name;
            room.MaxParticipants = maxParticipants;
            try
            {
                _chatStore.UpdateRoomSettings(room.Id, name, maxParticipants, now);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not update room settings for {RoomCode}.", room.Id);
                error = "Não foi possível salvar as alterações.";
                return false;
            }

            if (nameChanged)
            {
                chatChanged |= AddSystemMessageLocked(room, $"O nome da sala foi alterado para {name}.");
            }
            if (maxChanged)
            {
                chatChanged |= AddSystemMessageLocked(
                    room,
                    $"O limite da sala foi alterado para {maxParticipants} pessoas.");
            }
            room.LastActivityAt = now;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
        return true;
    }


    public ModerationNoticeView? TakeNotice(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        lock (_sync)
        {
            if (!_notices.TryGetValue(code, out var notices) ||
                !notices.TryGetValue(guestId, out var notice))
            {
                return null;
            }

            notices.Remove(guestId);
            if (notices.Count == 0)
            {
                _notices.Remove(code);
            }
            return notice;
        }
    }


    private void SetNoticeLocked(string roomId, string guestId, ModerationNoticeView notice)
    {
        if (!_notices.TryGetValue(roomId, out var notices))
        {
            notices = new Dictionary<string, ModerationNoticeView>(StringComparer.Ordinal);
            _notices[roomId] = notices;
        }
        notices[guestId] = notice;
    }


    private void ClearNoticeLocked(string roomId, string guestId)
    {
        if (_notices.TryGetValue(roomId, out var notices))
        {
            notices.Remove(guestId);
            if (notices.Count == 0)
            {
                _notices.Remove(roomId);
            }
        }
    }


    private static string NormalizeDeviceId(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        return value.Length <= 160 ? value : value[..160];
    }


    private static string NormalizeReason(string? raw, int maxLength)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }
        return value.Length <= maxLength ? value : value[..maxLength];
    }


    private static string FormatDuration(int minutes)
    {
        if (minutes >= 1440 && minutes % 1440 == 0)
        {
            var days = minutes / 1440;
            return days == 1 ? "1 dia" : $"{days} dias";
        }
        if (minutes >= 60 && minutes % 60 == 0)
        {
            var hours = minutes / 60;
            return hours == 1 ? "1 hora" : $"{hours} horas";
        }
        return minutes == 1 ? "1 minuto" : $"{minutes} minutos";
    }

}
