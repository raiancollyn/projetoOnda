namespace Onda.Services;

/// <summary>
/// Password grants. A grant survives restarts so a redeploy does not send
/// everyone back to the gate.
/// </summary>
public sealed class RoomAccessStore(SqliteDatabase database)
{
    public bool HasRoomAccess(string roomId, string guestId, string passwordFingerprint)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 FROM room_access
            WHERE room_id = $roomId AND guest_id = $guestId AND password_fingerprint = $fingerprint
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$guestId", guestId);
        command.Parameters.AddWithValue("$fingerprint", passwordFingerprint);
        return command.ExecuteScalar() is not null;
    }

    public void GrantRoomAccess(
        string roomId,
        string guestId,
        string passwordFingerprint,
        DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO room_access (room_id, guest_id, password_fingerprint, granted_at_ms)
            VALUES ($roomId, $guestId, $fingerprint, $now)
            ON CONFLICT(room_id, guest_id) DO UPDATE SET
                password_fingerprint = excluded.password_fingerprint,
                granted_at_ms = excluded.granted_at_ms;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$guestId", guestId);
        command.Parameters.AddWithValue("$fingerprint", passwordFingerprint);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    public void RevokeRoomAccess(string roomId, string guestId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM room_access WHERE room_id = $roomId AND guest_id = $guestId;";
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$guestId", guestId);
        command.ExecuteNonQuery();
    }

    /// <summary>Remove autorizações concedidas antes do instante informado.</summary>
    public int DeleteRoomAccessOlderThan(DateTimeOffset cutoff)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM room_access WHERE granted_at_ms < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", cutoff.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }
}
