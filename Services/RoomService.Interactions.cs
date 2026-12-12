using Onda.Models;

namespace Onda.Services;

public sealed record AttachmentDownloadView(
    string FilePath,
    string FileName,
    string ContentType,
    long SizeBytes);

public sealed record SaveAttachmentResult(
    ChatSendStatus Status,
    string? Error,
    ChatAttachmentView? Attachment)
{
    public bool Success => Status == ChatSendStatus.Sent;
}

public sealed partial class RoomService
{
    /// <summary>Emojis aceitos no servidor; o cliente só oferece esta lista.</summary>
    public static readonly IReadOnlyList<string> ReactionEmojis =
        ["👍", "❤️", "😂", "👏", "🎉", "🤔"];

    private const int ReactionWindowSeconds = 10;
    private const int ReactionWindowLimit = 20;
    private static readonly TimeSpan ReactionCooldown = TimeSpan.FromMilliseconds(400);

    public bool SetLocked(string? rawCode, string ownerId, bool locked, out string? error)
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
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                error = "Sala não encontrada.";
                return false;
            }

            if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            if (room.IsLocked == locked)
            {
                return true;
            }

            room.IsLocked = locked;
            room.LastActivityAt = _time.GetUtcNow();
            _lifecycle.PersistLocked(room, room.LastActivityAt);
            chatChanged = _chat.AddSystemMessage(
                room,
                locked
                    ? "O administrador bloqueou a entrada de novas pessoas."
                    : "O administrador liberou a entrada na sala.");
        }

        RaiseRoomChanged(code);
        RaiseLobbyChanged();
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }

        return true;
    }

    public bool MuteAllParticipants(string? rawCode, string ownerId, out string? error)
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
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                error = "Sala não encontrada.";
                return false;
            }

            if (!string.Equals(room.OwnerId, ownerId, StringComparison.Ordinal))
            {
                error = "Apenas o administrador da sala pode fazer isso.";
                return false;
            }

            var now = _time.GetUtcNow();
            room.MuteAllRequestedAt = now;
            room.LastActivityAt = now;
            chatChanged = _chat.AddSystemMessage(
                room,
                "O administrador silenciou todos os microfones.");
        }

        RaiseRoomChanged(code);
        if (chatChanged)
        {
            RaiseChatChanged(code);
        }

        return true;
    }

    /// <summary>Levanta ou abaixa a mão. Retorna o estado novo quando a sala existe.</summary>
    public bool? ToggleHand(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        bool? raised = null;
        lock (_sync)
        {
            if (!_lifecycle.TryGet(code, out var room) ||
                !room.Participants.TryGetValue(guestId, out var participant))
            {
                return null;
            }

            participant.HandRaised = !participant.HandRaised;
            participant.LastSeen = _time.GetUtcNow();
            room.LastActivityAt = participant.LastSeen;
            raised = participant.HandRaised;
        }

        RaiseRoomChanged(code);
        return raised;
    }

    public void SetConnectionQuality(string? rawCode, string guestId, string quality)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        var normalized = ConnectionQualityLevels.Normalize(quality);
        var changed = false;
        lock (_sync)
        {
            if (_lifecycle.TryGet(code, out var room) &&
                room.Participants.TryGetValue(guestId, out var participant) &&
                !string.Equals(participant.ConnectionQuality, normalized, StringComparison.Ordinal))
            {
                participant.ConnectionQuality = normalized;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseRoomChanged(code);
        }
    }

    public bool SendReaction(string? rawCode, string guestId, string? emoji, out string? error)
    {
        error = null;
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        var normalized = (emoji ?? string.Empty).Trim();
        if (!ReactionEmojis.Contains(normalized, StringComparer.Ordinal))
        {
            error = "Reação inválida.";
            return false;
        }

        RoomReactionView? reaction = null;
        lock (_sync)
        {
            if (!_lifecycle.TryGet(code, out var room) ||
                !room.Participants.TryGetValue(guestId, out var participant))
            {
                error = "Você não está mais nesta sala.";
                return false;
            }

            var now = _time.GetUtcNow();
            if (now - participant.LastReactionAt < ReactionCooldown)
            {
                return true;
            }

            if (now - participant.ReactionWindowStart >= TimeSpan.FromSeconds(ReactionWindowSeconds))
            {
                participant.ReactionWindowStart = now;
                participant.ReactionWindowCount = 0;
            }

            if (participant.ReactionWindowCount >= ReactionWindowLimit)
            {
                error = "Muitas reações em pouco tempo. Aguarde alguns segundos.";
                return false;
            }

            participant.ReactionWindowCount++;
            participant.LastReactionAt = now;
            participant.LastSeen = now;
            room.LastActivityAt = now;
            reaction = new RoomReactionView(room.Id, participant.Id, participant.Name, normalized, now);
        }

        if (reaction is not null)
        {
            ReactionReceived?.Invoke(reaction);
        }

        return true;
    }

    /// <summary>
    /// Grava o arquivo no disco e publica a mensagem com os metadados. O envio
    /// é serializado por sala para que o limite de espaço não seja furado por
    /// dois uploads simultâneos.
    /// </summary>
    public async Task<SaveAttachmentResult> SaveAttachmentAsync(
        string? rawCode,
        string guestId,
        string? fileName,
        string? contentType,
        long length,
        Stream body,
        CancellationToken cancellationToken)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return new SaveAttachmentResult(ChatSendStatus.Rejected, "Sala não encontrada.", null);
        }

        string? error;
        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return new SaveAttachmentResult(ChatSendStatus.Rejected, "Sala não encontrada.", null);
            }

            if (!room.Participants.TryGetValue(guestId, out var participant))
            {
                return new SaveAttachmentResult(
                    ChatSendStatus.Rejected,
                    "Você não está mais nesta sala.",
                    null);
            }

            if (participant.ChatBlocked)
            {
                return new SaveAttachmentResult(
                    ChatSendStatus.Rejected,
                    "O administrador bloqueou o chat para você.",
                    null);
            }

            if (!CanStoreAttachmentLocked(room, length, out error))
            {
                return new SaveAttachmentResult(ChatSendStatus.Rejected, error, null);
            }
        }

        var gate = _attachmentGates.GetOrAdd(code, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            lock (_sync)
            {
                var room = EnsureRoomLocked(code);
                if (room is null || !room.Participants.ContainsKey(guestId))
                {
                    return new SaveAttachmentResult(
                        ChatSendStatus.Rejected,
                        "Você não está mais nesta sala.",
                        null);
                }

                if (!CanStoreAttachmentLocked(room, length, out error))
                {
                    return new SaveAttachmentResult(ChatSendStatus.Rejected, error, null);
                }
            }

            PendingAttachment pending;
            try
            {
                pending = await _chatStore.WriteAttachmentAsync(
                    code,
                    fileName ?? "arquivo",
                    contentType ?? "application/octet-stream",
                    length,
                    body,
                    cancellationToken);
            }
            catch (AttachmentException ex)
            {
                return new SaveAttachmentResult(ChatSendStatus.Rejected, ex.Message, null);
            }

            var result = default(ChatSendResult);
            lock (_sync)
            {
                var room = EnsureRoomLocked(code);
                if (room is null)
                {
                    _chatStore.DiscardAttachment(pending);
                    return new SaveAttachmentResult(
                        ChatSendStatus.Rejected,
                        "Sala não encontrada.",
                        null);
                }

                result = _chat.TrySendAttachment(
                    room,
                    guestId,
                    pending,
                    _time.GetUtcNow(),
                    out _);
            }

            if (result.Status != ChatSendStatus.Sent)
            {
                _chatStore.DiscardAttachment(pending);
                return new SaveAttachmentResult(result.Status, result.Error, null);
            }

            RaiseChatChanged(code);
            return new SaveAttachmentResult(
                ChatSendStatus.Sent,
                null,
                new ChatAttachmentView(
                    pending.Id,
                    pending.FileName,
                    pending.SizeBytes,
                    pending.ContentType,
                    pending.IsImage));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new SaveAttachmentResult(
                ChatSendStatus.Rejected,
                "Não foi possível salvar o arquivo. Tente novamente.",
                null);
        }
        finally
        {
            gate.Release();
        }
    }

    public AttachmentDownloadView? GetAttachmentDownload(
        string? rawCode,
        string guestId,
        string attachmentId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null || string.IsNullOrWhiteSpace(attachmentId) ||
            attachmentId.Length > 64 || !attachmentId.All(Uri.IsHexDigit))
        {
            return null;
        }

        lock (_sync)
        {
            if (!_lifecycle.TryGet(code, out var room) ||
                !room.Participants.ContainsKey(guestId))
            {
                return null;
            }

            var stored = _chatStore.GetAttachment(room.Id, attachmentId);
            if (stored is null)
            {
                return null;
            }

            var path = _chatStore.GetAttachmentPath(room.Id, attachmentId);
            return File.Exists(path)
                ? new AttachmentDownloadView(path, stored.FileName, stored.ContentType, stored.SizeBytes)
                : null;
        }
    }

    private bool CanStoreAttachmentLocked(RoomState room, long length, out string? error)
    {
        error = null;
        if (length <= 0)
        {
            error = "O arquivo está vazio.";
            return false;
        }

        var maxFile = _chatStore.MaxAttachmentBytes;
        if (length > maxFile)
        {
            error = $"O arquivo passa do limite de {FormatBytes(maxFile)}.";
            return false;
        }

        var (bytes, count) = _chatStore.GetAttachmentUsage(room.Id);
        if (count >= _chatStore.MaxRoomAttachments)
        {
            error = $"Esta sala já tem {_chatStore.MaxRoomAttachments} arquivos. Apague a sala para liberar espaço.";
            return false;
        }

        if (bytes + length > _chatStore.MaxRoomAttachmentBytes)
        {
            error =
                $"Esta sala chegou ao limite de {FormatBytes(_chatStore.MaxRoomAttachmentBytes)} em arquivos.";
            return false;
        }

        if (_chatStore.GetTotalAttachmentUsage() + length > _chatStore.MaxTotalAttachmentBytes)
        {
            error = "O armazenamento de arquivos do serviço está cheio. Tente novamente mais tarde.";
            return false;
        }

        return true;
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };
}
