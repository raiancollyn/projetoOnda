using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed record ModerationResult(
    bool Success,
    string? Error,
    bool RoomChanged,
    bool LobbyChanged,
    bool ChatChanged,
    RoomBanView? Ban = null);

/// <summary>
/// Regras de moderação: bloqueios, castigo, expulsão, banimento, dono e avisos.
/// Opera sobre o RoomState compartilhado; o RoomService mantém o lock global,
/// os eventos e o roteamento da fachada.
/// </summary>
public sealed class RoomModerationService
{
    private readonly ChatStore _chatStore;
    private readonly RoomChatService _chat;
    private readonly RoomPasswordService _passwords;
    private readonly TimeProvider _time;
    private readonly ILogger<RoomModerationService> _logger;
    private readonly Dictionary<string, Dictionary<string, ModerationNoticeView>> _notices =
        new(StringComparer.OrdinalIgnoreCase);

    public RoomModerationService(
        ChatStore chatStore,
        RoomChatService chat,
        RoomPasswordService passwords,
        TimeProvider time,
        ILogger<RoomModerationService> logger)
    {
        _chatStore = chatStore;
        _chat = chat;
        _passwords = passwords;
        _time = time;
        _logger = logger;
    }

    internal ModerationResult SetBlock(
        RoomState room,
        string ownerId,
        string targetId,
        string action,
        bool blocked,
        DateTimeOffset now)
    {
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
        }

        if (!room.Participants.TryGetValue(targetId, out var target))
        {
            return new ModerationResult(false, "Participante não encontrado.", false, false, false);
        }

        if (string.Equals(targetId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Você não pode moderar a si mesmo.", false, false, false);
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
                return new ModerationResult(false, "Ação de bloqueio inválida.", false, false, false);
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
        var chatChanged = _chat.AddSystemMessage(
            room,
            $"{ownerName} {verb} {actionLabel} de {target.Name}.");
        room.LastActivityAt = now;
        return new ModerationResult(true, null, true, false, chatChanged);
    }

    internal ModerationResult SetPunishment(
        RoomState room,
        string ownerId,
        string targetId,
        int? durationMinutes,
        bool remove,
        DateTimeOffset now)
    {
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
        }

        if (!room.Participants.TryGetValue(targetId, out var target) ||
            string.Equals(targetId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Participante inválido.", false, false, false);
        }

        var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
        bool chatChanged;
        if (remove)
        {
            if (target.PunishedUntil is null)
            {
                return new ModerationResult(false, "Este participante não está de castigo.", false, false, false);
            }

            target.PunishedUntil = null;
            chatChanged = _chat.AddSystemMessage(
                room,
                $"{ownerName} removeu o castigo de {target.Name}.");
        }
        else
        {
            if (durationMinutes is not { } minutes || minutes is < 1 or > 10080)
            {
                return new ModerationResult(false, "Informe um castigo entre 1 minuto e 7 dias.", false, false, false);
            }

            target.PunishedUntil = now.AddMinutes(minutes);
            target.MicOn = false;
            target.CameraOn = false;
            target.ScreenOn = false;
            target.ScreenWithAudio = false;
            target.Speaking = false;
            chatChanged = _chat.AddSystemMessage(
                room,
                $"{ownerName} colocou {target.Name} de castigo por {FormatDuration(minutes)}.");
        }

        room.LastActivityAt = now;
        return new ModerationResult(true, null, true, false, chatChanged);
    }

    internal ModerationResult Kick(
        RoomState room,
        string ownerId,
        string targetId,
        string reason,
        DateTimeOffset now)
    {
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
        }

        if (!room.Participants.TryGetValue(targetId, out var target) ||
            string.Equals(targetId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Participante inválido.", false, false, false);
        }

        var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
        room.Participants.Remove(targetId);
        EndVisit(room, targetId, now);
        _passwords.RevokeAccess(room.Id, targetId);
        SetNotice(room.Id, targetId, new ModerationNoticeView("kick", reason, null, false));

        var suffix = string.IsNullOrWhiteSpace(reason) ? string.Empty : $" Motivo: {reason}";
        var chatChanged = _chat.AddSystemMessage(
            room,
            $"{ownerName} expulsou {target.Name}.{suffix}");
        if (room.Participants.Count == 0)
        {
            room.EmptySince = now;
            PersistEmptySince(room);
        }
        room.LastActivityAt = now;
        return new ModerationResult(true, null, true, true, chatChanged);
    }

    internal ModerationResult Ban(
        RoomState room,
        string ownerId,
        string targetId,
        string reason,
        int? durationMinutes,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return new ModerationResult(false, "Informe o motivo do banimento.", false, false, false);
        }
        if (durationMinutes is { } minutes && minutes is < 1 or > 525600)
        {
            return new ModerationResult(false, "A duração do banimento é inválida.", false, false, false);
        }
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
        }
        if (!room.Participants.TryGetValue(targetId, out var target) ||
            string.Equals(targetId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Participante inválido.", false, false, false);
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
            return new ModerationResult(false, "Não foi possível salvar o banimento.", false, false, false);
        }

        var ban = new RoomBanView(
            string.Empty,
            target.Name,
            reason,
            now,
            expiresAt,
            ownerName,
            deviceId,
            expiresAt is null);

        room.Participants.Remove(targetId);
        EndVisit(room, targetId, now);
        _passwords.RevokeAccess(room.Id, targetId);
        SetNotice(room.Id, targetId, new ModerationNoticeView("ban", reason, expiresAt, expiresAt is null));

        var durationText = expiresAt is null
            ? "permanentemente"
            : $"por {FormatDuration((int)Math.Ceiling((expiresAt.Value - now).TotalMinutes))}";
        var chatChanged = _chat.AddSystemMessage(
            room,
            $"{ownerName} baniu {target.Name} {durationText}. Motivo: {reason}");
        if (room.Participants.Count == 0)
        {
            room.EmptySince = now;
            PersistEmptySince(room);
        }
        room.LastActivityAt = now;
        return new ModerationResult(true, null, true, true, chatChanged, ban);
    }

    internal ModerationResult RemoveBan(
        RoomState room,
        string ownerId,
        string banId,
        DateTimeOffset now)
    {
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
        }

        try
        {
            if (!_chatStore.RemoveBan(room.Id, banId))
            {
                return new ModerationResult(false, "Banimento não encontrado.", false, false, false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove a ban for room {RoomCode}.", room.Id);
            return new ModerationResult(false, "Não foi possível remover o banimento.", false, false, false);
        }

        var ownerName = room.Participants.GetValueOrDefault(ownerId)?.Name ?? room.OwnerName;
        var chatChanged = _chat.AddSystemMessage(room, $"{ownerName} removeu um banimento.");
        room.LastActivityAt = now;
        return new ModerationResult(true, null, false, false, chatChanged);
    }

    internal ModerationResult TransferOwnership(
        RoomState room,
        string ownerId,
        string targetId,
        DateTimeOffset now)
    {
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
        }

        if (!room.Participants.TryGetValue(targetId, out var target) ||
            string.Equals(targetId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Escolha outro participante para administrar a sala.", false, false, false);
        }

        var previousOwnerName = room.OwnerName;
        room.OwnerId = target.Id;
        room.OwnerName = target.Name;
        PersistOwner(room, now);
        var chatChanged = _chat.AddSystemMessage(
            room,
            $"{previousOwnerName} passou a administração da sala para {target.Name}.");
        room.LastActivityAt = now;
        return new ModerationResult(true, null, true, true, chatChanged);
    }

    internal ModerationResult UpdateRoomSettings(
        RoomState room,
        string ownerId,
        string name,
        int maxParticipants,
        DateTimeOffset now)
    {
        if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
        {
            return new ModerationResult(false, "Apenas o administrador da sala pode fazer isso.", false, false, false);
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
            return new ModerationResult(false, "Não foi possível salvar as alterações.", false, false, false);
        }

        var chatChanged = false;
        if (nameChanged)
        {
            chatChanged |= _chat.AddSystemMessage(room, $"O nome da sala foi alterado para {name}.");
        }
        if (maxChanged)
        {
            chatChanged |= _chat.AddSystemMessage(
                room,
                $"O limite da sala foi alterado para {maxParticipants} pessoas.");
        }
        room.LastActivityAt = now;
        return new ModerationResult(true, null, true, true, chatChanged);
    }

    public RoomBanView? GetActiveBan(string roomId, string? deviceId, DateTimeOffset now)
    {
        var normalizedDeviceId = NormalizeDeviceId(deviceId);
        if (string.IsNullOrEmpty(normalizedDeviceId))
        {
            return null;
        }

        try
        {
            return _chatStore.GetActiveBan(roomId, normalizedDeviceId, now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not check ban for room {RoomId}.", roomId);
            return null;
        }
    }

    public IReadOnlyList<RoomBanView> GetBans(string roomId, DateTimeOffset now)
    {
        try
        {
            return _chatStore.GetBans(roomId, now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read bans for room {RoomId}.", roomId);
            return [];
        }
    }

    public ModerationNoticeView? TakeNotice(string roomId, string guestId)
    {
        if (!_notices.TryGetValue(roomId, out var notices) ||
            !notices.TryGetValue(guestId, out var notice))
        {
            return null;
        }

        notices.Remove(guestId);
        if (notices.Count == 0)
        {
            _notices.Remove(roomId);
        }
        return notice;
    }

    public void SetNotice(string roomId, string guestId, ModerationNoticeView notice)
    {
        if (!_notices.TryGetValue(roomId, out var notices))
        {
            notices = new Dictionary<string, ModerationNoticeView>(StringComparer.Ordinal);
            _notices[roomId] = notices;
        }
        notices[guestId] = notice;
    }

    public void ClearNotice(string roomId, string guestId)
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

    public static string NormalizeDeviceId(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        return value.Length <= 160 ? value : value[..160];
    }

    public static string NormalizeReason(string? raw, int maxLength)
    {
        var value = (raw ?? string.Empty).Trim();
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    public static string FormatDuration(int minutes)
    {
        if (minutes < 60)
        {
            return $"{minutes} minuto{(minutes == 1 ? string.Empty : "s")}";
        }

        var hours = minutes / 60;
        if (hours < 24)
        {
            return $"{hours} hora{(hours == 1 ? string.Empty : "s")}";
        }

        var days = hours / 24;
        return $"{days} dia{(days == 1 ? string.Empty : "s")}";
    }

    private void EndVisit(RoomState room, string guestId, DateTimeOffset leftAt)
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

    private void PersistEmptySince(RoomState room)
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

    private void PersistOwner(RoomState room, DateTimeOffset now)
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
}
