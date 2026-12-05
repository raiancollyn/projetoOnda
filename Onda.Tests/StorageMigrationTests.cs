using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Onda.Models;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class StorageMigrationTests : IDisposable
{
    private readonly string _directory;

    public StorageMigrationTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "onda-migrations", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void MigratesLegacyDatabaseAndRecordsVersion()
    {
        var databasePath = Path.Combine(_directory, "legacy.db");
        using (var connection = new SqliteConnection($"Data Source={databasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE rooms (
                    id TEXT NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL,
                    owner_id TEXT NOT NULL,
                    owner_name TEXT NOT NULL,
                    created_at_ms INTEGER NOT NULL,
                    last_activity_ms INTEGER NOT NULL,
                    password_salt TEXT NULL,
                    password_hash TEXT NULL
                );

                INSERT INTO rooms VALUES (
                    'legacy', 'Sala antiga', 'owner', 'Dono',
                    1767225600000, 1767225600000, NULL, NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        var store = new ChatStore(
            new StorageOptions { DatabasePath = databasePath },
            new TestHostEnvironment(_directory),
            NullLogger<ChatStore>.Instance);

        using var verify = new SqliteConnection($"Data Source={databasePath}");
        verify.Open();

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = verify.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(rooms);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }
        }

        Assert.Contains("empty_since_ms", columns);
        Assert.Contains("max_participants", columns);

        using (var migration = verify.CreateCommand())
        {
            migration.CommandText =
                "SELECT COUNT(*) FROM schema_migrations WHERE version = 1;";
            Assert.Equal(1L, (long)migration.ExecuteScalar()!);
        }

        Assert.NotNull(store.GetRoom("legacy"));
    }

    [Fact]
    public void RunsMigrationsOnlyOnce()
    {
        var databasePath = Path.Combine(_directory, "repeat.db");

        _ = new ChatStore(
            new StorageOptions { DatabasePath = databasePath },
            new TestHostEnvironment(_directory),
            NullLogger<ChatStore>.Instance);

        _ = new ChatStore(
            new StorageOptions { DatabasePath = databasePath },
            new TestHostEnvironment(_directory),
            NullLogger<ChatStore>.Instance);

        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM schema_migrations WHERE version = 1;";
        Assert.Equal(1L, (long)command.ExecuteScalar()!);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Diretório temporário descartável.
        }
    }
}
