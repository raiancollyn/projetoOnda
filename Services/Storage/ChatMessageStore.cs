using Onda.Models;

namespace Onda.Services;

/// <summary>Chat message persistence and per-room trimming.</summary>
public sealed class ChatMessageStore(SqliteDatabase database)
{
    public (string MessageId, IReadOnlyList<string> RemovedAttachmentIds) AppendMessage(
        string roomId,
        string? senderId,
        string senderName,
        string body,
        DateTimeOffset sentAt,
        bool isSystem,
        int maxMessages,
        ChatAttachmentView? attachment = null)
    {
        var messageId = Guid.NewGuid().ToString("N");
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO room_messages (
                    id, room_id, sender_id, sender_name, body, sent_at_ms, is_system,
                    attachment_id, attachment_name, attachment_size, attachment_content_type
                )
                VALUES (
                    $id, $roomId, $senderId, $senderName, $body, $sentAt, $isSystem,
                    $attachmentId, $attachmentName, $attachmentSize, $attachmentContentType
                );
                """;
            insert.Parameters.AddWithValue("$id", messageId);
            insert.Parameters.AddWithValue("$roomId", roomId);
            insert.Parameters.AddWithValue("$senderId", (object?)senderId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$senderName", senderName);
            insert.Parameters.AddWithValue("$body", body);
            insert.Parameters.AddWithValue("$sentAt", sentAt.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$isSystem", isSystem ? 1 : 0);
            insert.Parameters.AddWithValue("$attachmentId", (object?)attachment?.Id ?? DBNull.Value);
            insert.Parameters.AddWithValue("$attachmentName", (object?)attachment?.FileName ?? DBNull.Value);
            insert.Parameters.AddWithValue(
                "$attachmentSize",
                attachment is null ? DBNull.Value : attachment.SizeBytes);
            insert.Parameters.AddWithValue(
                "$attachmentContentType",
                (object?)attachment?.ContentType ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        if (attachment is not null)
        {
            using var attach = connection.CreateCommand();
            attach.Transaction = transaction;
            attach.CommandText = """
                INSERT INTO room_attachments (
                    id, room_id, message_id, file_name, content_type, size_bytes, created_at_ms
                )
                VALUES (
                    $id, $roomId, $messageId, $fileName, $contentType, $sizeBytes, $createdAt
                );
                """;
            attach.Parameters.AddWithValue("$id", attachment.Id);
            attach.Parameters.AddWithValue("$roomId", roomId);
            attach.Parameters.AddWithValue("$messageId", messageId);
            attach.Parameters.AddWithValue("$fileName", attachment.FileName);
            attach.Parameters.AddWithValue("$contentType", attachment.ContentType);
            attach.Parameters.AddWithValue("$sizeBytes", attachment.SizeBytes);
            attach.Parameters.AddWithValue("$createdAt", sentAt.ToUnixTimeMilliseconds());
            attach.ExecuteNonQuery();
        }

        var removedAttachmentIds = new List<string>();
        if (maxMessages > 0)
        {
            var removedMessageIds = new List<string>();
            using (var trim = connection.CreateCommand())
            {
                trim.Transaction = transaction;
                trim.CommandText = """
                    DELETE FROM room_messages
                    WHERE room_id = $roomId
                      AND rowid NOT IN (
                          SELECT rowid
                          FROM room_messages
                          WHERE room_id = $roomId
                          ORDER BY sent_at_ms DESC, rowid DESC
                          LIMIT $maxMessages
                      )
                    RETURNING id, attachment_id;
                    """;
                trim.Parameters.AddWithValue("$roomId", roomId);
                trim.Parameters.AddWithValue("$maxMessages", maxMessages);
                using var reader = trim.ExecuteReader();
                while (reader.Read())
                {
                    removedMessageIds.Add(reader.GetString(0));
                    if (!reader.IsDBNull(1))
                    {
                        removedAttachmentIds.Add(reader.GetString(1));
                    }
                }
            }

            if (removedMessageIds.Count > 0)
            {
                using var deleteAttachments = connection.CreateCommand();
                deleteAttachments.Transaction = transaction;
                var names = string.Join(
                    ", ",
                    removedMessageIds.Select((_, index) => $"$m{index}"));
                deleteAttachments.CommandText =
                    $"DELETE FROM room_attachments WHERE message_id IN ({names});";
                for (var index = 0; index < removedMessageIds.Count; index++)
                {
                    deleteAttachments.Parameters.AddWithValue(
                        $"$m{index}",
                        removedMessageIds[index]);
                }
                deleteAttachments.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return (messageId, removedAttachmentIds);
    }

    public IReadOnlyList<ChatMessageView> GetRecentMessages(string roomId, int maxMessages)
    {
        if (maxMessages <= 0)
        {
            return [];
        }

        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, sender_id, sender_name, body, sent_at_ms, is_system,
                   attachment_id, attachment_name, attachment_size, attachment_content_type
            FROM (
                SELECT id, sender_id, sender_name, body, sent_at_ms, is_system,
                       attachment_id, attachment_name, attachment_size, attachment_content_type,
                       rowid AS sequence
                FROM room_messages
                WHERE room_id = $roomId
                ORDER BY sent_at_ms DESC, rowid DESC
                LIMIT $maxMessages
            )
            ORDER BY sent_at_ms ASC, sequence ASC;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$maxMessages", maxMessages);

        var messages = new List<ChatMessageView>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ChatAttachmentView? attachment = null;
            if (!reader.IsDBNull(6))
            {
                var contentType = reader.IsDBNull(9) ? "application/octet-stream" : reader.GetString(9);
                attachment = new ChatAttachmentView(
                    reader.GetString(6),
                    reader.IsDBNull(7) ? "arquivo" : reader.GetString(7),
                    reader.IsDBNull(8) ? 0 : reader.GetInt64(8),
                    contentType,
                    contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
            }

            messages.Add(new ChatMessageView(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.GetInt64(5) != 0,
                attachment));
        }

        return messages;
    }
}
