using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Owns the SQLite file: path resolution, connections, schema, backups and
/// checkpointing. Cohesive stores share one instance instead of duplicating
/// connection handling.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly ILogger _logger;

    public SqliteDatabase(StorageOptions options, IHostEnvironment environment, ILogger logger)
    {
        _logger = logger;

        var configuredPath = string.IsNullOrWhiteSpace(options.DatabasePath)
            ? Path.Combine("Data", "onda.db")
            : options.DatabasePath.Trim();

        _databasePath = Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(environment.ContentRootPath, configuredPath);

        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 5
        }.ToString();

        Initialize();
    }

    public string DatabasePath => _databasePath;

    /// <summary>
    /// Confirma que o banco continua acessível e com o esquema esperado.
    /// Usado pelo endpoint <c>/health</c> para o healthcheck do contêiner.
    /// </summary>
    public bool TryCheckHealth(out string? error)
    {
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM rooms;";
            command.ExecuteScalar();
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Gera uma cópia consistente do banco com <c>VACUUM INTO</c>, sem parar o
    /// app, e remove as cópias mais antigas que o limite de retenção.
    /// </summary>
    /// <returns>Caminho do arquivo de backup criado.</returns>
    public string CreateBackup(string directory, int retention)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Informe um diretório para o backup.", nameof(directory));
        }

        Directory.CreateDirectory(directory);

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var target = Path.Combine(directory, $"onda-{stamp}.db");
        var temporary = target + ".tmp";

        if (File.Exists(temporary))
        {
            File.Delete(temporary);
        }

        try
        {
            using (var connection = OpenConnection())
            using (var command = connection.CreateCommand())
            {
                // VACUUM INTO grava um banco íntegro, sem depender do WAL.
                command.CommandText = "VACUUM INTO $target;";
                command.Parameters.AddWithValue("$target", temporary);
                command.ExecuteNonQuery();
            }

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A cópia temporária será sobrescrita no próximo backup.
                }
            }
        }

        PruneBackups(directory, retention);
        return target;
    }

    internal SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA secure_delete=ON;";
        command.ExecuteNonQuery();
        return connection;
    }

    internal void Checkpoint(SqliteConnection connection)
    {
        try
        {
            using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
        }
        catch (SqliteException ex)
        {
            _logger.LogWarning(ex, "Could not checkpoint SQLite at {DatabasePath}.", _databasePath);
        }
    }

    private static void PruneBackups(string directory, int retention)
    {
        if (retention <= 0)
        {
            return;
        }

        var backups = Directory
            .EnumerateFiles(directory, "onda-*.db")
            .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
            .Skip(retention)
            .ToArray();

        foreach (var backup in backups)
        {
            try
            {
                File.Delete(backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Se o arquivo estiver em uso, a próxima execução tenta de novo.
            }
        }
    }

    private void Initialize()
    {
        using var connection = OpenConnection();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA wal_autocheckpoint=1000;";
            command.ExecuteNonQuery();
        }

        using (var schema = connection.CreateCommand())
        {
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

        EnsureRoomColumn(connection, "empty_since_ms", "INTEGER NULL");
        EnsureRoomColumn(connection, "max_participants", "INTEGER NOT NULL DEFAULT 0");

        // This index must be created only after the column exists on databases
        // created by older versions. Creating it in the schema batch above
        // fails on those databases because CREATE TABLE IF NOT EXISTS does not
        // add new columns.
        using (var index = connection.CreateCommand())
        {
            index.CommandText = """
                CREATE INDEX IF NOT EXISTS ix_rooms_empty_since
                    ON rooms(empty_since_ms);
                """;
            index.ExecuteNonQuery();
        }

        // After a process restart no browser/native session is authoritative.
        // Give every room a fresh 30-minute grace window, while preserving an
        // already-running empty window from before the restart.
        using (var markEmpty = connection.CreateCommand())
        {
            markEmpty.CommandText = """
                UPDATE rooms
                SET empty_since_ms = $now
                WHERE empty_since_ms IS NULL;
                """;
            markEmpty.Parameters.AddWithValue(
                "$now",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            markEmpty.ExecuteNonQuery();
        }

        // Any visit left open by the previous process ended at startup.
        using (var closeVisits = connection.CreateCommand())
        {
            closeVisits.CommandText = """
                UPDATE room_visits
                SET left_at_ms = $now
                WHERE left_at_ms IS NULL;
                """;
            closeVisits.Parameters.AddWithValue(
                "$now",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            closeVisits.ExecuteNonQuery();
        }

        _logger.LogInformation(
            "SQLite persistence ready at {DatabasePath}; rooms and history are preserved.",
            _databasePath);
    }

    private static void EnsureRoomColumn(SqliteConnection connection, string column, string definition)
    {
        var exists = false;
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(rooms);";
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
            alter.CommandText = $"ALTER TABLE rooms ADD COLUMN {column} {definition};";
            alter.ExecuteNonQuery();
        }
    }
}
