using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public enum ChatSendStatus
{
    Sent,
    Ignored,
    Rejected
}

public sealed record ChatSendResult(ChatSendStatus Status, string? Error);

/// <summary>
/// Regras e persistência do chat da sala. Recebe o RoomState já carregado e
/// não faz lock: o RoomService mantém o lock global e coordena os eventos.
/// </summary>
public sealed class RoomChatService
{
    public const int MaxChatMessages = 120;
    public const int MaxStoredMessages = 2000;

    private const int WindowSeconds = 10;
    private const int WindowLimit = 12;
    private static readonly TimeSpan DuplicateCooldown = TimeSpan.FromMilliseconds(180);

    private readonly ChatStore _chatStore;
    private readonly TimeProvider _time;
    private readonly ILogger<RoomChatService> _logger;

    public RoomChatService(
        ChatStore chatStore,
        TimeProvider time,
        ILogger<RoomChatService> logger)
    {
        _chatStore = chatStore;
        _time = time;
        _logger = logger;
    }

    internal ChatSendResult TrySend(
        RoomState room,
        string guestId,
        string text,
        DateTimeOffset now)
    {
        if (!room.Participants.TryGetValue(guestId, out var participant))
        {
            return new ChatSendResult(ChatSendStatus.Rejected, "Você não está mais nesta sala.");
        }

        if (participant.ChatBlocked)
        {
            return new ChatSendResult(
                ChatSendStatus.Rejected,
                "O administrador bloqueou o chat para você.");
        }

        // A tiny cooldown makes accidental double-enter harmless without getting in the way.
        if (now - participant.LastMessageAt < DuplicateCooldown)
        {
            return new ChatSendResult(ChatSendStatus.Ignored, null);
        }

        if (now - participant.ChatWindowStart >= TimeSpan.FromSeconds(WindowSeconds))
        {
            participant.ChatWindowStart = now;
            participant.ChatWindowCount = 0;
        }

        if (participant.ChatWindowCount >= WindowLimit)
        {
            return new ChatSendResult(
                ChatSendStatus.Rejected,
                "Você está enviando mensagens rápido demais. Aguarde alguns segundos.");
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
            return new ChatSendResult(
                ChatSendStatus.Rejected,
                "Não foi possível salvar a mensagem. Tente novamente.");
        }

        participant.ChatWindowCount++;
        participant.LastMessageAt = now;
        participant.LastSeen = now;
        room.LastActivityAt = now;
        return new ChatSendResult(ChatSendStatus.Sent, null);
    }

    /// <summary>
    /// Publica o anexo já gravado no disco como mensagem do chat. O chamador
    /// deve descartar o arquivo quando o resultado não for <see cref="ChatSendStatus.Sent"/>.
    /// </summary>
    internal ChatSendResult TrySendAttachment(
        RoomState room,
        string guestId,
        PendingAttachment pending,
        DateTimeOffset now,
        out string? messageId)
    {
        messageId = null;
        if (!room.Participants.TryGetValue(guestId, out var participant))
        {
            return new ChatSendResult(ChatSendStatus.Rejected, "Você não está mais nesta sala.");
        }

        if (participant.ChatBlocked)
        {
            return new ChatSendResult(
                ChatSendStatus.Rejected,
                "O administrador bloqueou o chat para você.");
        }

        if (now - participant.ChatWindowStart >= TimeSpan.FromSeconds(WindowSeconds))
        {
            participant.ChatWindowStart = now;
            participant.ChatWindowCount = 0;
        }

        if (participant.ChatWindowCount >= WindowLimit)
        {
            return new ChatSendResult(
                ChatSendStatus.Rejected,
                "Você está enviando arquivos rápido demais. Aguarde alguns segundos.");
        }

        var attachment = new ChatAttachmentView(
            pending.Id,
            pending.FileName,
            pending.SizeBytes,
            pending.ContentType,
            pending.IsImage);

        try
        {
            messageId = _chatStore.AppendMessage(
                room.Id,
                participant.Id,
                participant.Name,
                pending.FileName,
                now,
                isSystem: false,
                MaxStoredMessages,
                attachment);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not persist an attachment message for room {RoomCode}.", room.Id);
            return new ChatSendResult(
                ChatSendStatus.Rejected,
                "Não foi possível salvar o arquivo. Tente novamente.");
        }

        participant.ChatWindowCount++;
        participant.LastMessageAt = now;
        participant.LastSeen = now;
        room.LastActivityAt = now;
        return new ChatSendResult(ChatSendStatus.Sent, null);
    }

    public IReadOnlyList<ChatMessageView> GetMessages(string roomId)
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

    internal bool AddSystemMessage(RoomState room, string text)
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
