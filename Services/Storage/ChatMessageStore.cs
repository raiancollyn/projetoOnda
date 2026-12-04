using Onda.Models;

namespace Onda.Services;

/// <summary>Chat message persistence and per-room trimming.</summary>
public sealed class ChatMessageStore(SqliteDatabase database)
{
    public void AppendMessage(
        string roomId,
        string? senderId,
        string senderName,
        string body,
        DateTimeOffset sentAt,
        bool isSystem,
        int maxMessages)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO room_messages (
                    id, room_id, sender_id, sender_name, body, sent_at_ms, is_system
                )
                VALUES (
                    $id, $roomId, $senderId, $senderName, $body, $sentAt, $isSystem
                );
                """;
            insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            insert.Parameters.AddWithValue("$roomId", roomId);
            insert.Parameters.AddWithValue("$senderId", (object?)senderId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$senderName", senderName);
            insert.Parameters.AddWithValue("$body", body);
            insert.Parameters.AddWithValue("$sentAt", sentAt.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$isSystem", isSystem ? 1 : 0);
            insert.ExecuteNonQuery();
        }

        if (maxMessages > 0)
        {
            using var trim = connection.CreateCommand();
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
                  );
                """;
            trim.Parameters.AddWithValue("$roomId", roomId);
            trim.Parameters.AddWithValue("$maxMessages", maxMessages);
            trim.ExecuteNonQuery();
        }

        transaction.Commit();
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
            SELECT id, sender_id, sender_name, body, sent_at_ms, is_system
            FROM (
                SELECT id, sender_id, sender_name, body, sent_at_ms, is_system, rowid AS sequence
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
            messages.Add(new ChatMessageView(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.GetInt64(5) != 0));
        }

        return messages;
    }
}
