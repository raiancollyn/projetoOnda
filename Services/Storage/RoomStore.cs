namespace Onda.Services;

/// <summary>
/// Rooms, settings, visits and room-level cleanup. Kept alongside the
/// cross-table deletes so room lifecycle changes stay in one place.
/// </summary>
public sealed class RoomStore(SqliteDatabase database)
{
    public void InsertRoom(
        string id,
        string name,
        string ownerId,
        string ownerName,
        DateTimeOffset createdAt,
        string? passwordSalt,
        string? passwordHash,
        DateTimeOffset? emptySince,
        int maxParticipants,
        bool isLocked = false)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO rooms (
                id, name, owner_id, owner_name, created_at_ms, last_activity_ms,
                password_salt, password_hash, empty_since_ms, max_participants, is_locked
            )
            VALUES (
                $id, $name, $ownerId, $ownerName, $createdAt, $lastActivity,
                $passwordSalt, $passwordHash, $emptySince, $maxParticipants, $isLocked
            );
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$ownerId", ownerId);
        command.Parameters.AddWithValue("$ownerName", ownerName);
        command.Parameters.AddWithValue("$createdAt", createdAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$lastActivity", createdAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$passwordSalt", (object?)passwordSalt ?? DBNull.Value);
        command.Parameters.AddWithValue("$passwordHash", (object?)passwordHash ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$emptySince",
            emptySince.HasValue ? emptySince.Value.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$maxParticipants", maxParticipants);
        command.Parameters.AddWithValue("$isLocked", isLocked ? 1 : 0);
        command.ExecuteNonQuery();
    }

    public void SetLocked(string roomId, bool locked, DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE rooms
            SET is_locked = $locked, last_activity_ms = $lastActivity
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$locked", locked ? 1 : 0);
        command.Parameters.AddWithValue("$lastActivity", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", roomId);
        command.ExecuteNonQuery();
    }

    public void UpdateOwnerName(string roomId, string ownerName, DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE rooms
            SET owner_name = $ownerName, last_activity_ms = $lastActivity
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$ownerName", ownerName);
        command.Parameters.AddWithValue("$lastActivity", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", roomId);
        command.ExecuteNonQuery();
    }

    public void UpdateOwner(string roomId, string ownerId, string ownerName, DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE rooms
            SET owner_id = $ownerId,
                owner_name = $ownerName,
                last_activity_ms = $lastActivity
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$ownerId", ownerId);
        command.Parameters.AddWithValue("$ownerName", ownerName);
        command.Parameters.AddWithValue("$lastActivity", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", roomId);
        command.ExecuteNonQuery();
    }

    public void UpdateRoomSettings(
        string roomId,
        string name,
        int maxParticipants,
        DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE rooms
            SET name = $name,
                max_participants = $maxParticipants,
                last_activity_ms = $lastActivity
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$maxParticipants", maxParticipants);
        command.Parameters.AddWithValue("$lastActivity", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", roomId);
        command.ExecuteNonQuery();
    }

    public PersistedRoom? GetRoom(string roomId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, owner_id, owner_name, created_at_ms, last_activity_ms,
                   empty_since_ms, password_salt, password_hash, max_participants, is_locked
            FROM rooms
            WHERE id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", roomId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new PersistedRoom(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
            reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
            !reader.IsDBNull(10) && reader.GetInt32(10) == 1);
    }

    public int CountRooms()
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM rooms;";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    public bool RoomExists(string roomId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM rooms WHERE id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", roomId);
        return command.ExecuteScalar() is not null;
    }

    public void SetEmptySince(string roomId, DateTimeOffset? emptySince)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE rooms
            SET empty_since_ms = $emptySince
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue(
            "$emptySince",
            emptySince.HasValue ? emptySince.Value.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$id", roomId);
        command.ExecuteNonQuery();
    }

    public void StartVisit(
        string roomId,
        string guestId,
        string guestName,
        int avatarTone,
        DateTimeOffset joinedAt)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO room_visits (
                id, room_id, guest_id, guest_name, avatar_tone, joined_at_ms, left_at_ms
            )
            VALUES (
                $id, $roomId, $guestId, $guestName, $avatarTone, $joinedAt, NULL
            );
            """;
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$guestId", guestId);
        command.Parameters.AddWithValue("$guestName", guestName);
        command.Parameters.AddWithValue("$avatarTone", avatarTone);
        command.Parameters.AddWithValue("$joinedAt", joinedAt.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    public void EndVisit(string roomId, string guestId, DateTimeOffset leftAt)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE room_visits
            SET left_at_ms = $leftAt
            WHERE id = (
                SELECT id
                FROM room_visits
                WHERE room_id = $roomId
                  AND guest_id = $guestId
                  AND left_at_ms IS NULL
                ORDER BY joined_at_ms DESC
                LIMIT 1
            );
            """;
        command.Parameters.AddWithValue("$leftAt", leftAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$guestId", guestId);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<string> DeleteExpiredEmptyRooms(DateTimeOffset cutoff)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        var ids = new List<string>();
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            // RETURNING makes the check-and-delete atomic with respect to a
            // concurrent join that clears empty_since_ms.
            delete.CommandText = """
                DELETE FROM rooms
                WHERE empty_since_ms IS NOT NULL
                  AND empty_since_ms <= $cutoff
                RETURNING id;
                """;
            delete.Parameters.AddWithValue("$cutoff", cutoff.ToUnixTimeMilliseconds());
            using var reader = delete.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
        }

        transaction.Commit();
        if (ids.Count > 0)
        {
            database.Checkpoint(connection);
        }

        return ids;
    }

    public void DeleteRoom(string roomId)
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var deleteAccess = connection.CreateCommand())
        {
            deleteAccess.Transaction = transaction;
            deleteAccess.CommandText = "DELETE FROM room_access WHERE room_id = $roomId;";
            deleteAccess.Parameters.AddWithValue("$roomId", roomId);
            deleteAccess.ExecuteNonQuery();
        }

        using (var deleteVisits = connection.CreateCommand())
        {
            deleteVisits.Transaction = transaction;
            deleteVisits.CommandText = "DELETE FROM room_visits WHERE room_id = $roomId;";
            deleteVisits.Parameters.AddWithValue("$roomId", roomId);
            deleteVisits.ExecuteNonQuery();
        }

        using (var deleteMessages = connection.CreateCommand())
        {
            deleteMessages.Transaction = transaction;
            deleteMessages.CommandText = "DELETE FROM room_messages WHERE room_id = $roomId;";
            deleteMessages.Parameters.AddWithValue("$roomId", roomId);
            deleteMessages.ExecuteNonQuery();
        }

        using (var deleteRoom = connection.CreateCommand())
        {
            deleteRoom.Transaction = transaction;
            deleteRoom.CommandText = "DELETE FROM rooms WHERE id = $roomId;";
            deleteRoom.Parameters.AddWithValue("$roomId", roomId);
            deleteRoom.ExecuteNonQuery();
        }

        transaction.Commit();

        // Force WAL content back into the main db and truncate the WAL, so a
        // closed room does not leave its messages behind in the side files.
        database.Checkpoint(connection);
    }

    public void ClearAllRooms()
    {
        using var connection = database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var deleteAccess = connection.CreateCommand())
        {
            deleteAccess.Transaction = transaction;
            deleteAccess.CommandText = "DELETE FROM room_access;";
            deleteAccess.ExecuteNonQuery();
        }

        using (var deleteVisits = connection.CreateCommand())
        {
            deleteVisits.Transaction = transaction;
            deleteVisits.CommandText = "DELETE FROM room_visits;";
            deleteVisits.ExecuteNonQuery();
        }

        using (var deleteMessages = connection.CreateCommand())
        {
            deleteMessages.Transaction = transaction;
            deleteMessages.CommandText = "DELETE FROM room_messages;";
            deleteMessages.ExecuteNonQuery();
        }

        using (var deleteRooms = connection.CreateCommand())
        {
            deleteRooms.Transaction = transaction;
            deleteRooms.CommandText = "DELETE FROM rooms;";
            deleteRooms.ExecuteNonQuery();
        }

        transaction.Commit();
        database.Checkpoint(connection);
    }
}
