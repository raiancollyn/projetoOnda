namespace Onda.Services;

/// <summary>Opaque guest cookie identity persisted in SQLite.</summary>
public sealed class GuestIdentityRepository(SqliteDatabase database)
{
    public PersistedGuestIdentity? GetGuestIdentity(string tokenHash)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT guest_id, name, avatar_tone
            FROM guest_identities
            WHERE token_hash = $tokenHash
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$tokenHash", tokenHash);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new PersistedGuestIdentity(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2));
    }

    public void UpsertGuestIdentity(
        string tokenHash,
        string guestId,
        string name,
        int avatarTone,
        DateTimeOffset now)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO guest_identities (
                token_hash, guest_id, name, avatar_tone, updated_at_ms
            )
            VALUES ($tokenHash, $guestId, $name, $avatarTone, $updatedAt)
            ON CONFLICT(token_hash) DO UPDATE SET
                guest_id = excluded.guest_id,
                name = excluded.name,
                avatar_tone = excluded.avatar_tone,
                updated_at_ms = excluded.updated_at_ms;
            """;
        command.Parameters.AddWithValue("$tokenHash", tokenHash);
        command.Parameters.AddWithValue("$guestId", guestId);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$avatarTone", avatarTone);
        command.Parameters.AddWithValue("$updatedAt", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    public int DeleteOlderThan(DateTimeOffset cutoff)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM guest_identities
            WHERE updated_at_ms < $cutoff;
            """;
        command.Parameters.AddWithValue("$cutoff", cutoff.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }
}
