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
        ChatSendResult result;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room))
            {
                error = "Você não está mais nesta sala.";
                return false;
            }

            result = _chat.TrySend(room, guestId, text, now);
        }

        error = result.Error;
        if (result.Status != ChatSendStatus.Sent)
        {
            return false;
        }

        RaiseChatChanged(code);
        return true;
    }


    public IReadOnlyList<ChatMessageView> GetChatMessages(string? rawCode)
    {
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

        return _chat.GetMessages(code);
    }


    private IReadOnlyList<ChatMessageView> LoadMessages(string roomId) =>
        _chat.GetMessages(roomId);

    private bool AddSystemMessageLocked(RoomState room, string text) =>
        _chat.AddSystemMessage(room, text);
}
