using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Onda.Services;

/// <summary>
/// Migrações versionadas do SQLite. Bancos antigos recebem a versão 1 de forma
/// idempotente; migrações futuras só rodam uma vez e ficam registradas em
/// <c>schema_migrations</c>.
/// </summary>
internal static class SchemaMigrations
{
    private static readonly (int Version, string Name, Action<SqliteConnection, SqliteTransaction> Apply)[] All =
    [
        (1, "initial schema", ApplyInitialSchema),
        (2, "attachments and locked rooms", ApplyAttachmentsSchema)
    ];

    public static void Apply(SqliteConnection connection, ILogger logger)
    {
        using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER NOT NULL PRIMARY KEY,
                    applied_at_ms INTEGER NOT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        var applied = new HashSet<int>();
        using (var query = connection.CreateCommand())
        {
            query.CommandText = "SELECT version FROM schema_migrations;";
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                applied.Add(reader.GetInt32(0));
            }
        }

        foreach (var migration in All)
        {
            if (applied.Contains(migration.Version))
            {
                continue;
            }

            using var transaction = connection.BeginTransaction();
            migration.Apply(connection, transaction);

            using (var record = connection.CreateCommand())
            {
                record.Transaction = transaction;
                record.CommandText = """
                    INSERT INTO schema_migrations (version, applied_at_ms)
                    VALUES ($version, $appliedAt);
                    """;
                record.Parameters.AddWithValue("$version", migration.Version);
                record.Parameters.AddWithValue(
                    "$appliedAt",
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                record.ExecuteNonQuery();
            }

            transaction.Commit();
            logger.LogInformation(
                "Applied SQLite migration {Version}: {Name}.",
                migration.Version,
                migration.Name);
        }
    }

    private static void ApplyInitialSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (var schema = connection.CreateCommand())
        {
            schema.Transaction = transaction;
            schema.CommandText = """
                CREATE TABLE IF NOT EXISTS rooms (
                    id TEXT NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL,
                    owner_id TEXT NOT NULL,
                    owner_name TEXT NOT NULL,
                    created_at_ms INTEGER NOT NULL,
                    last_activity_ms INTEGER NOT NULL,
                    password_salt TEXT NULL,
                    password_hash TEXT NULL,
                    empty_since_ms INTEGER NULL,
                    max_participants INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS room_messages (
                    id TEXT NOT NULL PRIMARY KEY,
                    room_id TEXT NOT NULL,
                    sender_id TEXT NULL,
                    sender_name TEXT NOT NULL,
                    body TEXT NOT NULL,
                    sent_at_ms INTEGER NOT NULL,
                    is_system INTEGER NOT NULL,
                    FOREIGN KEY (room_id) REFERENCES rooms(id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS ix_room_messages_room_time
                    ON room_messages(room_id, sent_at_ms);

                CREATE TABLE IF NOT EXISTS room_visits (
                    id TEXT NOT NULL PRIMARY KEY,
                    room_id TEXT NOT NULL,
                    guest_id TEXT NOT NULL,
                    guest_name TEXT NOT NULL,
                    avatar_tone INTEGER NOT NULL,
                    joined_at_ms INTEGER NOT NULL,
                    left_at_ms INTEGER NULL,
                    FOREIGN KEY (room_id) REFERENCES rooms(id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS ix_room_visits_room_time
                    ON room_visits(room_id, joined_at_ms);

                CREATE INDEX IF NOT EXISTS ix_room_visits_room_guest
                    ON room_visits(room_id, guest_id, joined_at_ms);

                CREATE TABLE IF NOT EXISTS room_access (
                    room_id TEXT NOT NULL,
                    guest_id TEXT NOT NULL,
                    password_fingerprint TEXT NOT NULL,
                    granted_at_ms INTEGER NOT NULL,
                    PRIMARY KEY (room_id, guest_id),
                    FOREIGN KEY (room_id) REFERENCES rooms(id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS guest_identities (
                    token_hash TEXT NOT NULL PRIMARY KEY,
                    guest_id TEXT NOT NULL,
                    name TEXT NOT NULL,
                    avatar_tone INTEGER NOT NULL,
                    updated_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS room_bans (
                    id TEXT NOT NULL PRIMARY KEY,
                    room_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    guest_name TEXT NOT NULL,
                    reason TEXT NOT NULL,
                    banned_at_ms INTEGER NOT NULL,
                    expires_at_ms INTEGER NULL,
                    banned_by_name TEXT NOT NULL,
                    FOREIGN KEY (room_id) REFERENCES rooms(id) ON DELETE CASCADE,
                    UNIQUE (room_id, device_id)
                );

                CREATE INDEX IF NOT EXISTS ix_room_bans_room_device
                    ON room_bans(room_id, device_id);
                """;
            schema.ExecuteNonQuery();
        }

        // Bancos criados antes das colunas novas precisam receber ALTER TABLE;
        // CREATE TABLE IF NOT EXISTS não adiciona colunas em tabelas existentes.
        EnsureRoomColumn(connection, transaction, "empty_since_ms", "INTEGER NULL");
        EnsureRoomColumn(connection, transaction, "max_participants", "INTEGER NOT NULL DEFAULT 0");

        using var index = connection.CreateCommand();
        index.Transaction = transaction;
        index.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_rooms_empty_since
                ON rooms(empty_since_ms);
            """;
        index.ExecuteNonQuery();
    }

    private static void ApplyAttachmentsSchema(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        EnsureRoomColumn(connection, transaction, "is_locked", "INTEGER NOT NULL DEFAULT 0");

        EnsureColumn(connection, transaction, "room_messages", "attachment_id", "TEXT NULL");
        EnsureColumn(connection, transaction, "room_messages", "attachment_name", "TEXT NULL");
        EnsureColumn(connection, transaction, "room_messages", "attachment_size", "INTEGER NULL");
        EnsureColumn(connection, transaction, "room_messages", "attachment_content_type", "TEXT NULL");

        using var schema = connection.CreateCommand();
        schema.Transaction = transaction;
        schema.CommandText = """
            CREATE TABLE IF NOT EXISTS room_attachments (
                id TEXT NOT NULL PRIMARY KEY,
                room_id TEXT NOT NULL,
                message_id TEXT NOT NULL,
                file_name TEXT NOT NULL,
                content_type TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                created_at_ms INTEGER NOT NULL,
                FOREIGN KEY (room_id) REFERENCES rooms(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS ix_room_attachments_room
                ON room_attachments(room_id);
            """;
        schema.ExecuteNonQuery();
    }

    private static void EnsureRoomColumn(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string column,
        string definition) =>
        EnsureColumn(connection, transaction, "rooms", column, definition);

    private static void EnsureColumn(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string column,
        string definition)
    {
        var exists = false;
        using (var info = connection.CreateCommand())
        {
            info.Transaction = transaction;
            info.CommandText = $"PRAGMA table_info({table});";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (!exists)
        {
            using var alter = connection.CreateCommand();
            alter.Transaction = transaction;
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
            alter.ExecuteNonQuery();
        }
    }
}
