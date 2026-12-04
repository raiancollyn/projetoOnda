using Onda.Models;

namespace Onda.Services;

/// <summary>Device bans scoped to a room.</summary>
public sealed class RoomBanStore(SqliteDatabase database)
{
    public RoomBanView? GetActiveBan(string roomId, string deviceId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, guest_name, reason, banned_at_ms, expires_at_ms, banned_by_name,
                   device_id
            FROM room_bans
            WHERE room_id = $roomId
              AND device_id = $deviceId
              AND (expires_at_ms IS NULL OR expires_at_ms > $now)
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$deviceId", deviceId);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new RoomBanView(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
            reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(4));
    }

    public IReadOnlyList<RoomBanView> GetBans(string roomId, DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, guest_name, reason, banned_at_ms, expires_at_ms, banned_by_name,
                   device_id
            FROM room_bans
            WHERE room_id = $roomId
              AND (expires_at_ms IS NULL OR expires_at_ms > $now)
            ORDER BY banned_at_ms DESC;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());

        var bans = new List<RoomBanView>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            bans.Add(new RoomBanView(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(4)));
        }

        return bans;
    }

    public void UpsertBan(
        string roomId,
        string deviceId,
        string guestName,
        string reason,
        DateTimeOffset bannedAt,
        DateTimeOffset? expiresAt,
        string bannedByName)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO room_bans (
                id, room_id, device_id, guest_name, reason, banned_at_ms,
                expires_at_ms, banned_by_name
            )
            VALUES (
                $id, $roomId, $deviceId, $guestName, $reason, $bannedAt,
                $expiresAt, $bannedByName
            )
            ON CONFLICT(room_id, device_id) DO UPDATE SET
                guest_name = excluded.guest_name,
                reason = excluded.reason,
                banned_at_ms = excluded.banned_at_ms,
                expires_at_ms = excluded.expires_at_ms,
                banned_by_name = excluded.banned_by_name;
            """;
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$deviceId", deviceId);
        command.Parameters.AddWithValue("$guestName", guestName);
        command.Parameters.AddWithValue("$reason", reason);
        command.Parameters.AddWithValue("$bannedAt", bannedAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue(
            "$expiresAt",
            expiresAt.HasValue ? expiresAt.Value.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$bannedByName", bannedByName);
        command.ExecuteNonQuery();
    }

    public bool RemoveBan(string roomId, string banId)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM room_bans
            WHERE room_id = $roomId AND id = $banId;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$banId", banId);
        return command.ExecuteNonQuery() > 0;
    }
}
