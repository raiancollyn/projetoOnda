using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    public bool SendChatMessage(string? rawCode, string guestId, string? rawText, out string? error)
    {
        error = null;
        if (!InputRules.TryNormalizeChat(rawText, out var text, out error))
        {
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !room.Participants.TryGetValue(guestId, out var participant))
            {
                error = "Você não está mais nesta sala.";
                return false;
            }

            if (participant.ChatBlocked)
            {
                error = "O administrador bloqueou o chat para você.";
                return false;
            }

            // A tiny cooldown makes accidental double-enter harmless without getting in the way.
            if (now - participant.LastMessageAt < TimeSpan.FromMilliseconds(180))
            {
                return true;
            }

            if (now - participant.ChatWindowStart >= TimeSpan.FromSeconds(ChatWindowSeconds))
            {
                participant.ChatWindowStart = now;
                participant.ChatWindowCount = 0;
            }

            if (participant.ChatWindowCount >= ChatWindowLimit)
            {
                error = "Você está enviando mensagens rápido demais. Aguarde alguns segundos.";
                return false;
            }

            try
            {
                _chatStore.AppendMessage(
                    room.Id,
                    participant.Id,
                    participant.Name,
                    text,
                    now,
                    isSystem: false,
                    MaxStoredMessages);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not persist a chat message for room {RoomCode}.", room.Id);
                error = "Não foi possível salvar a mensagem. Tente novamente.";
                return false;
            }

            participant.ChatWindowCount++;
            participant.LastMessageAt = now;
            participant.LastSeen = now;
            room.LastActivityAt = now;
        }

        RaiseChatChanged(code);
        return true;
    }


    public IReadOnlyList<ChatMessageView> GetChatMessages(string? rawCode)    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return [];
        }

        lock (_sync)
        {
            if (!_rooms.ContainsKey(code))
            {
                return [];
            }
        }

        return LoadMessages(code);
    }


    private IReadOnlyList<ChatMessageView> LoadMessages(string roomId)
    {
        try
        {
            return _chatStore.GetRecentMessages(roomId, MaxChatMessages);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read chat messages for room {RoomCode}.", roomId);
            return [];
        }
    }


    private bool AddSystemMessageLocked(RoomState room, string text)
    {
        try
        {
            _chatStore.AppendMessage(
                room.Id,
                senderId: null,
                senderName: string.Empty,
                text,
                _time.GetUtcNow(),
                isSystem: true,
                MaxStoredMessages);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist a system message for room {RoomCode}.", room.Id);
            return false;
        }
    }

}
