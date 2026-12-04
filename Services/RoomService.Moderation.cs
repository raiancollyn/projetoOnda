using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    public RoomBanView? GetActiveBan(string? rawCode, string? deviceId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            return room is null
                ? null
                : _moderation.GetActiveBan(room.Id, deviceId, _time.GetUtcNow());
        }
    }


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

        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.SetBlock(room, ownerId, targetId, action, blocked, _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        RaiseRoomChanged(code);
        if (result.ChatChanged)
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

        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.SetPunishment(
                room,
                ownerId,
                targetId,
                durationMinutes,
                remove,
                _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        RaiseRoomChanged(code);
        if (result.ChatChanged)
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

        var reason = RoomModerationService.NormalizeReason(rawReason, 300);
        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.Kick(room, ownerId, targetId, reason, _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (result.ChatChanged)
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
        var reason = RoomModerationService.NormalizeReason(rawReason, 300);
        if (string.IsNullOrWhiteSpace(reason))
        {
            error = "Informe o motivo do banimento.";
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.Ban(
                room,
                ownerId,
                targetId,
                reason,
                durationMinutes,
                _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        ban = result.Ban;
        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (result.ChatChanged)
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

        string roomId;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                return [];
            }

            roomId = room.Id;
        }

        return _moderation.GetBans(roomId, _time.GetUtcNow());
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

        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.RemoveBan(room, ownerId, banId, _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        if (result.ChatChanged)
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

        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.TransferOwnership(room, ownerId, targetId, _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (result.ChatChanged)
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

        ModerationResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            result = _moderation.UpdateRoomSettings(
                room,
                ownerId,
                name,
                maxParticipants,
                _time.GetUtcNow());
        }

        error = result.Error;
        if (!result.Success)
        {
            return false;
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (result.ChatChanged)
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
            return _moderation.TakeNotice(code, guestId);
        }
    }
}
